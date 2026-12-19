using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kx.Build;

/// <summary>Bind a release to a live annotation and a commit reachable from the triggering main revision.</summary>
internal static partial class ReleaseTags
{
    private const string Main = "refs/heads/main";
    private const string TagPrefix = "refs/tags/";
    private const string Dispatch = "product-tag-pushed";

    [GeneratedRegex(@"\A([a-z][a-z0-9-]*)/v((?:0|[1-9][0-9]*)(?:\.(?:0|[1-9][0-9]*)){2})\z")]
    internal static partial Regex TagPattern();

    internal static void Prepare() => Resolve(prepare: true);

    internal static void Verify() => Resolve();

    internal static void Recheck()
    {
        Resolve(recheck: true);
        if (Environment.GetEnvironmentVariable("KX_PLATFORM") is { Length: > 0 } platform)
        {
            Actions.Output("runner", platform switch
            {
                "linux" => "ubuntu-latest",
                "macos" => "macos-latest",
                "windows" => "windows-latest",
                _ => throw new InvalidOperationException("Unknown platform.")
            });
        }
    }

    internal static void Forward() => Forward((path, method, body) => Actions.Api(path, method, body));

    /// <summary>Forward only new annotations. The receiver on main verifies their targets independently.</summary>
    internal static void Forward(Func<string, string, object?, JsonElement> api)
    {
        Require(Actions.Required("GITHUB_EVENT_NAME") == "push", "Expected a tag push.");
        using var payload = ReadEvent();
        var push = payload.RootElement;
        var tag = NewTag(push);
        Require(Actions.Required("GITHUB_REF") == TagPrefix + tag, "Push ref differs from the workflow ref.");
        var sha = Actions.Required("GITHUB_SHA");
        var after = push.GetProperty("after").GetString() ?? "";
        Actions.ValidateSha(sha);
        Actions.ValidateSha(after);

        var repo = $"repos/{Actions.Required("GITHUB_REPOSITORY")}";
        var annotation = api($"{repo}/git/ref/tags/{tag}", "GET", null).GetProperty("object");
        Require(annotation.GetProperty("type").GetString() == "tag", "Use an annotated product tag.");
        var oid = annotation.GetProperty("sha").GetString() ?? "";
        Actions.ValidateSha(oid);
        var forwarded = new
        {
            @ref = TagPrefix + tag,
            before = push.GetProperty("before"),
            after,
            created = true,
            deleted = false,
            forced = false,
            sha,
            tag_oid = oid
        };
        api($"{repo}/dispatches", "POST", new { event_type = Dispatch, client_payload = new { push = forwarded } });
    }

    private static void Resolve(bool prepare = false, bool recheck = false)
    {
        var sha = Actions.Required("GITHUB_SHA");
        Actions.ValidateSha(sha);
        Require(Actions.Required("GITHUB_REF") == Main && Git("rev-parse", "HEAD") == sha,
            "Check out the triggering main commit.");

        using var payload = ReadEvent();
        var data = payload.RootElement;
        var manual = Actions.Required("GITHUB_EVENT_NAME") == "workflow_dispatch";
        JsonElement push = default;
        bool resume = false;
        string tag;
        if (manual)
        {
            Require(data.GetProperty("ref").GetString() is "main" or Main, "Use a manual dispatch on main.");
            var inputs = data.GetProperty("inputs");
            resume = ResumeRequested(inputs) || recheck;
            tag = $"{inputs.GetProperty("product").GetString()}/v{inputs.GetProperty("version").GetString()}";
        }
        else
        {
            Require(!prepare && !recheck && Actions.Required("GITHUB_EVENT_NAME") == "repository_dispatch" &&
                data.GetProperty("action").GetString() == Dispatch, "Expected a forwarded product tag.");
            push = data.GetProperty("client_payload").GetProperty("push");
            tag = NewTag(push);
        }

        var match = TagPattern().Match(tag);
        Require(match.Success, "Expected a product/vMAJOR.MINOR.PATCH tag.");
        var product = match.Groups[1].Value;
        var version = match.Groups[2].Value;
        var reference = TagPrefix + tag;
        Git("fetch", "--quiet", "--no-tags", "origin", Main);
        Git("merge-base", "--is-ancestor", sha, "FETCH_HEAD");

        string? package = null;
        if (prepare && !resume)
        {
            package = CheckSource(sha, product, version);
            if (Git("ls-remote", "--refs", "origin", reference).Length == 0)
            {
                Git("-c", "user.name=github-actions[bot]", "-c", "user.email=41898282+github-actions[bot]@users.noreply.github.com",
                    "tag", "--no-sign", "-a", tag, sha, "-m", $"Release {tag}");
                Git("push", "origin", $"{reference}:{reference}");
            }
        }

        // Read FETCH_HEAD rather than a local tag that may have been cached before a retry.
        Git("fetch", "--quiet", "--no-tags", "origin", reference);
        var oid = Git("rev-parse", "FETCH_HEAD");
        var commit = Git("rev-parse", "FETCH_HEAD^{commit}");
        var header = Git("cat-file", "tag", oid);
        Require(header.StartsWith($"object {commit}\ntype commit\ntag {tag}\n", StringComparison.Ordinal),
            "The annotation must name the requested tag and point directly to a commit.");
        if (manual)
        {
            Require(resume || commit == sha, "The existing tag targets another commit.");
        }
        else
        {
            bool Matches(string field) => push.GetProperty(field).GetString() is { } value && (value == oid || value == commit);
            Require(push.GetProperty("tag_oid").GetString() == oid && Matches("sha") && Matches("after"),
                "Live tag differs from the forwarded push.");
        }

        CheckPin("RELEASE_TAG_OID", oid);
        CheckPin("RELEASE_SOURCE_SHA", commit);
        Git("merge-base", "--is-ancestor", commit, sha);
        package ??= CheckSource(commit, product, version);
        Actions.Output("product", product);
        Actions.Output("package", package);
        Actions.Output("version", version);
        Actions.Output("tag", tag);
        Actions.Output("tag_oid", oid);
        Actions.Output("commit", commit);
    }

    private static bool ResumeRequested(JsonElement inputs)
    {
        if (!inputs.TryGetProperty("resume", out var value))
        {
            return false;
        }
        return value.ValueKind switch
        {
            JsonValueKind.True => true,
            JsonValueKind.False => false,
            JsonValueKind.String when value.GetString() is "true" or "false" => value.GetString() == "true",
            _ => throw new InvalidOperationException("Expected a boolean resume input.")
        };
    }

    private static string NewTag(JsonElement push)
    {
        var reference = push.GetProperty("ref").GetString() ?? "";
        Require(push.GetProperty("created").GetBoolean() && !push.GetProperty("deleted").GetBoolean() &&
            !push.GetProperty("forced").GetBoolean() && push.GetProperty("before").GetString() == new string('0', 40) &&
            reference.StartsWith(TagPrefix, StringComparison.Ordinal) && TagPattern().IsMatch(reference[TagPrefix.Length..]),
            "Expected a newly created product tag.");
        return reference[TagPrefix.Length..];
    }

    private static string CheckSource(string commit, string product, string version)
    {
        // Never evaluate historical project files in a job with write permissions.
        var package = Projects.Resolve(product);
        Actions.ValidatePackage(package, version);
        var project = Git("ls-tree", commit, "--", $"src/{package}/{package}.csproj");
        Require(project.StartsWith("100644 blob ", StringComparison.Ordinal) ||
            project.StartsWith("100755 blob ", StringComparison.Ordinal), "Project missing at the release commit.");

        // Tags predating project discovery also carry an explicit product-to-package mapping.
        const string legacy = ".github/ci/products.json";
        if (Git("ls-tree", commit, "--", legacy).Length != 0)
        {
            using var registry = JsonDocument.Parse(Git("cat-file", "blob", $"{commit}:{legacy}"));
            Require(registry.RootElement.TryGetProperty(product, out var id) && id.GetString() == package,
                "Product registration differs at the release commit.");
        }
        return package;
    }

    private static void CheckPin(string name, string actual)
    {
        var expected = Environment.GetEnvironmentVariable(name);
        Require(string.IsNullOrEmpty(expected) || actual == expected, $"{name} changed after validation.");
    }

    private static JsonDocument ReadEvent() => JsonDocument.Parse(File.ReadAllText(Actions.Required("GITHUB_EVENT_PATH")));

    private static string Git(params string[] args) => Command.Capture("git", args);

    private static void Require(bool condition, string message)
    {
        if (!condition)
        {
            throw new InvalidOperationException(message);
        }
    }
}
