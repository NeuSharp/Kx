namespace Kx.Build;

internal static class Packages
{
    private const string Candidates = "artifacts/packages";
    private const string Published = "artifacts/public";
    private static readonly HttpClient Client = new();

    /// <summary>Builds and tests a project once, then packs the same binaries for all consumers.</summary>
    internal static void Check(ProjectPlan project, string version)
    {
        var package = project.Package;
        Actions.ValidatePackage(package, version);
        var rehearsal = version.Contains("-ci.", StringComparison.Ordinal);
        var dependencies = project.Dependencies.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (dependencies.Length > 0 && !rehearsal)
        {
            throw new InvalidOperationException("Only rehearsals can supply local dependencies.");
        }

        foreach (var dependency in dependencies)
        {
            Actions.ValidatePackage(dependency, version);
            if (dependency == package)
            {
                throw new InvalidOperationException($"Unexpected self-reference to {package}.");
            }
        }

        var library = $"src/{package}/{package}.csproj";
        var tests = $"tests/{package}.Tests/{package}.Tests.csproj";
        var properties = new List<string> { "-p:Configuration=Release" };
        if (rehearsal || File.Exists(".github/ci/products.json"))
        {
            // Rehearsal packages share a private version. Older tags predate independent project versions.
            properties.Add($"-p:Version={version}");
        }
        else
        {
            Directory.CreateDirectory("artifacts");
            var path = Path.GetFullPath("artifacts/dependencies.props");
            File.WriteAllText(path, Projects.DependencyVersions(package, version));
            properties.Add($"-p:KxReleasePackage={package}");
            properties.Add($"-p:KxReleaseVersion={version}");
            properties.Add($"-p:KxDependencyVersions={path}");
        }

        Command.Run("dotnet", ["restore", tests, "--locked-mode", .. properties]);
        Command.Run("dotnet", "format", library, "--verify-no-changes", "--no-restore");
        Command.Run("dotnet", "format", tests, "--verify-no-changes", "--no-restore");
        Command.Run("dotnet", ["build", tests, "--no-restore", .. properties]);
        Command.Run("dotnet", "test", "--project", tests, "-c", "Release", "--no-build", "--minimum-expected-tests", "1",
            "--report-trx", "--coverage", "--coverage-output-format", "cobertura", "--results-directory", "artifacts/results");
        if (!project.Packable)
        {
            return;
        }

        var consumer = $"tests/consumers/{package}.cs";
        Command.Run("dotnet", "format", "whitespace", consumer, "--verify-no-changes");
        Command.Run("dotnet", ["pack", library, "--no-build", .. properties, "--output", Candidates]);
        Verify(package, version, Command.Capture("git", "rev-parse", "HEAD"));
        File.Copy(consumer, $"{Candidates}/consumer.cs", overwrite: true);
        if (rehearsal)
        {
            foreach (var id in dependencies)
            {
                Command.Run("dotnet", ["pack", $"src/{id}/{id}.csproj", "--no-build", .. properties, "--output", $"{Candidates}/dependencies"]);
            }

            // Select only this plan's dependencies even when several projects share the local output folder.
            File.WriteAllLines($"{Candidates}/dependencies.txt", dependencies);
        }
    }

    internal static void Verify(string package, string version, string commit)
    {
        Actions.ValidatePackage(package, version);
        new PackageVerifier(package, version, commit).VerifyPair(Candidates);
    }

    /// <summary>Installs the exact candidate in an independent application with a fresh NuGet cache.</summary>
    internal static void Consume(string package, string version, bool fromPublic = false)
    {
        Actions.ValidatePackage(package, version);
        var source = fromPublic ? Published : Candidates;
        var consumer = fromPublic ? $"tests/consumers/{package}.cs" : $"{Candidates}/consumer.cs";
        var work = Directory.CreateTempSubdirectory();
        try
        {
            var feed = work.CreateSubdirectory("feed").FullName;
            var app = work.CreateSubdirectory("app").FullName;
            var name = $"{package}.{version}.nupkg";
            File.Copy(Path.Combine(source, name), Path.Combine(feed, name));
            var pattern = package;
            if (!fromPublic && version.Contains("-ci.", StringComparison.Ordinal))
            {
                foreach (var id in File.ReadAllLines($"{Candidates}/dependencies.txt"))
                {
                    Actions.ValidatePackage(id, version);
                    var file = $"{id}.{version}.nupkg";
                    File.Copy($"{Candidates}/dependencies/{file}", Path.Combine(feed, file));
                    pattern = "Kx.*";
                }
            }

            File.Copy("global.json", Path.Combine(work.FullName, "global.json"));
            File.Copy(consumer, Path.Combine(app, "Program.cs"));
            File.WriteAllText(Path.Combine(app, "NuGet.config"), $"""
                <configuration>
                  <packageSources>
                    <clear />
                    <add key="candidate" value="../feed" />
                    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
                  </packageSources>
                  <packageSourceMapping>
                    <packageSource key="candidate"><package pattern="{pattern}" /></packageSource>
                    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
                  </packageSourceMapping>
                </configuration>
                """);
            File.WriteAllText(Path.Combine(app, "Consumer.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <OutputType>Exe</OutputType>
                    <TargetFramework>net11.0</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="{package}" Version="[{version}]" />
                  </ItemGroup>
                </Project>
                """);
            var environment = new Dictionary<string, string?> { ["NUGET_PACKAGES"] = Path.Combine(work.FullName, "packages") };
            Command.Execute("dotnet", app, environment, "restore", "--configfile", "NuGet.config");
            Command.Execute("dotnet", app, environment, "run", "--no-restore", "--configuration", "Release");
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    /// <summary>Checks NuGet.org's signed package against the tag and, during publication, the verified payload.</summary>
    internal static void Download(string package, string version, string commit, bool readback)
    {
        Actions.ValidatePackage(package, version);
        Directory.CreateDirectory(Published);
        var path = $"{Published}/{package}.{version}.nupkg";
        var id = package.ToLowerInvariant();
        var uri = new Uri($"https://api.nuget.org/v3-flatcontainer/{id}/{version}/{id}.{version}.nupkg");
        DownloadFileAsync(uri, path, readback).GetAwaiter().GetResult();
        Command.Run("dotnet", "nuget", "verify", "--all", path);
        var verifier = new PackageVerifier(package, version, commit);
        if (readback)
        {
            verifier.VerifyPair(Candidates, path);
        }
        else
        {
            verifier.VerifyPublished(path);
        }
    }

    private static async Task DownloadFileAsync(Uri uri, string path, bool readback)
    {
        // A newly published package can take several minutes to appear in the public feed.
        using var deadline = new CancellationTokenSource(TimeSpan.FromMinutes(readback ? 20 : 5));
        var retries = readback ? 60 : 3;
        for (var attempt = 0; ; attempt++)
        {
            using var request = CancellationTokenSource.CreateLinkedTokenSource(deadline.Token);
            request.CancelAfter(TimeSpan.FromSeconds(readback ? 45 : 60));
            try
            {
                await using var response = await Client.GetStreamAsync(uri, request.Token);
                await using var file = File.Create(path);
                await response.CopyToAsync(file, request.Token);
                return;
            }
            catch (Exception error) when (error is HttpRequestException or HttpIOException or OperationCanceledException
                && attempt < retries && !deadline.IsCancellationRequested)
            {
                Console.WriteLine($"Waiting for {uri}: {error.Message}");
                await Task.Delay(TimeSpan.FromSeconds(readback ? 15 : 2), deadline.Token);
            }
        }
    }
}
