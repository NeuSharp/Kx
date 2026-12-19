using System.Text.Json;

namespace Kx.Build;

internal static class Pipeline
{
    internal static string Package => Actions.Required("PACKAGE");
    internal static string Version => Actions.Required("PACKAGE_VERSION");
    private static string ReleaseCommit => Actions.Required("RELEASE_SOURCE_SHA");

    internal static bool NeedsTooling(string[] files) =>
        files.Length == 0 || files.Any(path => !path.EndsWith(".md", StringComparison.OrdinalIgnoreCase)
            && !path.StartsWith("src/", StringComparison.Ordinal) && !path.StartsWith("tests/", StringComparison.Ordinal));

    internal static void SelectProjects()
    {
        var revision = Environment.GetEnvironmentVariable("BASE_SHA");
        var title = Actions.Required("GITHUB_EVENT_NAME") == "pull_request" ? Actions.Required("PR_TITLE") : null;
        Projects.CheckSolution();
        var selected = Projects.Plan(revision, title);
        var matrix = JsonSerializer.Serialize(selected, JsonSerializerOptions.Web);
        Console.WriteLine(matrix);
        Actions.Output("matrix", matrix);
        Actions.Output("tooling", NeedsTooling(Projects.Changes(revision)) ? "true" : "false");
        var summary = string.Join(", ", selected.Select(project => project.Package));
        File.AppendAllText(Actions.Required("GITHUB_STEP_SUMMARY"), $"Selected checks: {summary}\n");
    }

    internal static void CheckTooling()
    {
        const string tests = "eng/Kx.Build.Tests/Kx.Build.Tests.csproj";
        Command.Run("dotnet", "restore", tests, "--locked-mode");
        foreach (var project in new[] { "eng/Kx.Build/Kx.Build.csproj", tests })
        {
            Command.Run("dotnet", "format", project, "--no-restore", "--verify-no-changes");
        }
        Command.Run("dotnet", "build", tests, "--no-restore", "-c", "Release");
        Command.Run("dotnet", "test", "--project", tests, "-c", "Release", "--no-build", "--minimum-expected-tests", "1");
    }

    internal static void Verify(string[] keys)
    {
        var revision = Environment.GetEnvironmentVariable(GitHooks.BaseVariable);
        var files = Projects.Changes(revision);
        if (!Projects.DocsOnly(files))
        {
            Projects.CheckSolution();
            if (keys.Length == 0 && NeedsTooling(files))
            {
                CheckTooling();
            }
            var selected = keys.Length == 0 ? Projects.Plan(revision, null) : Projects.Select(keys);
            var version = $"0.0.0-ci.{DateTimeOffset.UtcNow.ToUnixTimeSeconds()}.{Environment.ProcessId}";
            foreach (var project in selected)
            {
                Packages.Check(project, version);
                if (project.Packable)
                {
                    Packages.Consume(project.Package, version);
                }
            }
        }
        if (Environment.GetEnvironmentVariable(GitHooks.ReceiptVariable) is { } path)
        {
            using var receipt = File.Open(path, FileMode.CreateNew);
        }
    }

    /// <summary>Always execute the trusted build tool, even when the package source predates NUKE.</summary>
    internal static void CheckProject()
    {
        var sha = Actions.Required("SOURCE");
        Actions.ValidateSha(sha);
        var project = new ProjectPlan(Package, bool.Parse(Actions.Required("PACKABLE")),
            Environment.GetEnvironmentVariable("DEPENDENCIES") ?? "");
        var root = Environment.CurrentDirectory;
        try
        {
            if (sha != Actions.Required("GITHUB_SHA"))
            {
                RequireAncestor(sha);
                Environment.CurrentDirectory = Path.Join(root, "..", "historical");
            }
            if (Command.Capture("git", "rev-parse", "HEAD") != sha)
            {
                throw new InvalidOperationException("Source does not match the selected revision.");
            }
            Packages.Check(project, Version);
        }
        finally
        {
            Environment.CurrentDirectory = root;
        }
    }

    private static void RequireAncestor(string sha)
    {
        Actions.ValidateSha(sha);
        var trigger = Actions.Required("GITHUB_SHA");
        if (Actions.Required("GITHUB_REF") != "refs/heads/main" || Command.Capture("git", "rev-parse", "HEAD") != trigger)
        {
            throw new InvalidOperationException("Expected the triggering revision of main.");
        }
        Command.Run("git", "merge-base", "--is-ancestor", sha, trigger);
    }

    internal static void VerifyRelease()
    {
        if (Actions.Required("MACOS_STATUS") is not ("verified" or "deferred"))
        {
            throw new InvalidOperationException("Unconfirmed macOS result.");
        }
        Packages.Verify(Package, Version, ReleaseCommit);
    }

    internal static void PushPackage()
    {
        Actions.ValidatePackage(Package, Version);
        if (Actions.Required("TAG") != $"{Actions.Required("PRODUCT")}/v{Version}" ||
            !ReleaseTags.TagPattern().IsMatch(Actions.Required("TAG")) || Actions.Required("GITHUB_REF") != "refs/heads/main")
        {
            throw new InvalidOperationException("Expected a stable release on main.");
        }
        Command.Run("dotnet", "nuget", "push", $"artifacts/packages/{Package}.{Version}.nupkg",
            "--source", "https://api.nuget.org/v3/index.json", "--skip-duplicate");
    }

    internal static void Download(bool readback) => Packages.Download(Package, Version, ReleaseCommit, readback);

    internal static void ConsumePublic()
    {
        RequireAncestor(ReleaseCommit);
        Actions.ValidatePackage(Package, Version);
        Command.Run("git", "restore", $"--source={ReleaseCommit}", "--", $"tests/consumers/{Package}.cs");
        Packages.Consume(Package, Version, fromPublic: true);
    }
}
