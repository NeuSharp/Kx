using System.Net;
using System.Text.Json;

namespace Kx.Build;

internal static class ReleaseNotes
{
    private sealed record Release(long Id, string? Body);

    internal static void Create() => Publish(recheck: false);

    internal static void Update() => Publish(recheck: true);

    private static void Publish(bool recheck) => Publish(recheck, Actions.Required,
        args => Command.TryCapture("git", args), (path, method, body) => Actions.Api(path, method, body));

    /// <summary>Only a publication may create a release. A platform recheck updates an existing release.</summary>
    internal static void Publish(bool recheck, Func<string, string> env, Func<string[], (int ExitCode, string Output)> git,
        Func<string, string, object?, JsonElement> api)
    {
        var tag = env("TAG");
        var product = env("PRODUCT");
        var version = env("PACKAGE_VERSION");
        var package = env("PACKAGE");
        var oid = env("RELEASE_TAG_OID");
        var commit = env("RELEASE_SOURCE_SHA");
        Actions.ValidateSha(oid);
        Actions.ValidateSha(commit);
        Actions.ValidatePackage(package, version);
        if (!ReleaseTags.TagPattern().IsMatch(tag) || tag != $"{product}/v{version}")
        {
            throw new InvalidOperationException("Unexpected product tag.");
        }

        var repository = env("GITHUB_REPOSITORY");
        var releases = $"repos/{repository}/releases";
        var endpoint = $"{releases}/tags/{Uri.EscapeDataString(tag)}";
        Release Read()
        {
            var release = api(endpoint, "GET", null);
            var id = release.GetProperty("id").GetInt64();
            if (id <= 0 || release.GetProperty("tag_name").GetString() != tag ||
                release.GetProperty("draft").GetBoolean() || release.GetProperty("prerelease").GetBoolean())
            {
                throw new InvalidOperationException("Expected a published release for this tag.");
            }

            return new Release(id, release.GetProperty("body").GetString());
        }

        Release? original;
        try
        {
            original = Read();
        }
        catch (HttpRequestException error) when (!recheck && error.StatusCode == HttpStatusCode.NotFound)
        {
            original = null;
        }

        var before = original is null ? Changelog(git, commit, tag, product, package, version) : original.Body ?? "";
        var body = PlatformReport.Render(before, oid, $"{env("GITHUB_SERVER_URL")}/{repository}", env("GITHUB_RUN_ID"),
            recheck, env(recheck ? "KX_PLATFORM" : "MACOS_STATUS"));

        // Check both the live annotation and the commit we tested just before writing.
        var reference = $"refs/tags/{tag}";
        var (exitCode, output) = git(["ls-remote", "origin", reference, reference + "^{}"]);
        var refs = output.ReplaceLineEndings("\n").Split('\n');
        if (exitCode != 0 || !refs.Contains($"{oid}\t{reference}") || !refs.Contains($"{commit}\t{reference}^{{}}"))
        {
            throw new InvalidOperationException("The release tag or source has changed.");
        }

        if (original is null)
        {
            api(releases, "POST", new { tag_name = tag, target_commitish = commit, name = $"{package} {version}", body });
        }
        else if (body != before)
        {
            if (Read() != original)
            {
                throw new InvalidOperationException("The release was edited during verification.");
            }
            api($"{releases}/{original.Id}", "PATCH", new { body });
        }
    }

    private static string Changelog(Func<string[], (int ExitCode, string Output)> git, string commit, string tag,
        string product, string package, string version)
    {
        var (status, previous) = git(["describe", "--abbrev=0", "--match", $"{product}/v[0-9]*", "--exclude", tag, commit]);
        var range = status == 0 ? $"{previous}..{commit}" : commit;
        var (exitCode, log) = git(["log", "--no-merges", "--format=- %s (%h)", range, "--",
            $"src/{package}", $"tests/{package}.Tests", $"tests/consumers/{package}.cs",
            "Directory.Build.props", "Directory.Build.targets", "Directory.Packages.props"]);
        if (exitCode != 0)
        {
            throw new InvalidOperationException("Cannot read package history.");
        }

        return $"""
            [{package} {version} on NuGet.org](https://www.nuget.org/packages/{package}/{version})

                dotnet package add {package} --version {version}

            {log}
            """;
    }
}
