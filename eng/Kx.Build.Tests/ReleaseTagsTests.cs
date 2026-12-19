using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kx.Build.Tests;

[TestClass]
public sealed class ReleaseTagsTests : IDisposable
{
    private const string Tag = "hello/v0.1.0";
    private const string Main = "refs/heads/main";
    private readonly LocalGitEnvironment _environment = new();
    private readonly string _original = Environment.CurrentDirectory;

    private void Set(string name, string? value) => _environment.Set(name, value);

    [TestInitialize]
    public void CreateLocalOrigin()
    {
        var checkout = Git("rev-parse", "--show-toplevel");
        Set("RELEASE_TAG_OID", null);
        Set("RELEASE_SOURCE_SHA", null);
        Set("KX_PLATFORM", null);
        Set("GITHUB_EVENT_PATH", Path.Join(_environment.Root, "event.json"));
        Set("GITHUB_OUTPUT", Path.Join(_environment.Root, "outputs"));
        Set("GITHUB_REF", Main);

        Environment.CurrentDirectory = _environment.Root;
        Git("init", "-q", "--bare", "-b", "main", "origin.git");
        Git("init", "-q", "-b", "main", "work");
        Environment.CurrentDirectory = Path.Join(_environment.Root, "work");
        Git("config", "user.name", "Tester");
        Git("config", "user.email", "test@example.com");
        Git("config", "advice.nestedTag", "false");
        Git("remote", "add", "origin", Path.Join(_environment.Root, "origin.git"));
        File.Copy(Path.Join(checkout, "global.json"), "global.json");
        Project("Kx.Hello");
        Project("Kx.Other");
        Project("Kx.Disabled", false);
        Advance();
    }

    public void Dispose()
    {
        Environment.CurrentDirectory = _original;
        _environment.Dispose();
    }

    [TestMethod]
    public void InvalidInputsAndMissingTagsDoNotCreateReleases()
    {
        foreach (var version in new[] { "01.2.3", "1.2", "1.2.3-rc.1", "1.2.3+build", "1.2.3\n" })
        {
            Manual(version: version);
            Reject(ReleaseTags.Prepare);
        }
        foreach (var product in new[] { "../hello", "Hello", "hello/v2", "hello\n", "disabled", "missing" })
        {
            Manual(product);
            Reject(ReleaseTags.Prepare);
        }
        Manual(resume: "invalid");
        Reject(ReleaseTags.Prepare);
        Manual(resume: "true");
        Reject(ReleaseTags.Prepare);
        Reject(ReleaseTags.Verify);
        Manual();
        Reject(ReleaseTags.Verify);
        Reject(ReleaseTags.Recheck);
        Set("GITHUB_REF", "refs/heads/other");
        Reject(ReleaseTags.Prepare);
        Assert.IsEmpty(Git("ls-remote", "--tags", "origin"));
    }

    [TestMethod]
    public void LegacyTagsRequireTheSameRegistrationAndAnExistingProject()
    {
        Directory.CreateDirectory(".github/ci");
        File.WriteAllText(".github/ci/products.json", """{"hello":"Kx.Hello","other":"Kx.Legacy","newer":"Kx.Newer"}""");
        var legacy = Advance();
        foreach (var product in new[] { "hello", "other", "newer" })
        {
            Git("tag", "-a", $"{product}/v0.1.0", "-m", "Legacy");
        }
        Git("push", "-q", "origin", "--tags");
        File.Delete(".github/ci/products.json");
        Project("Kx.Newer");
        Advance();
        Manual(resume: "true");
        ReleaseTags.Verify();
        Assert.Contains($"commit={legacy}\n", ReadOutputs());
        Manual("other", resume: "true");
        Reject(ReleaseTags.Verify);
        Manual("newer", resume: "true");
        Reject(ReleaseTags.Recheck);
    }

    [TestMethod]
    public void PreparationIsIdempotentAndOnlyExplicitRecoveryCanUseAnEarlierCommit()
    {
        var source = Git("rev-parse", "HEAD");
        Manual();
        ReleaseTags.Prepare();
        var oid = Git("rev-parse", Tag);
        var expected = $"product=hello\npackage=Kx.Hello\nversion=0.1.0\ntag={Tag}\ntag_oid={oid}\ncommit={source}\n";
        Assert.AreEqual(expected, ReadOutputs());
        ReleaseTags.Prepare();
        Assert.AreEqual(expected, ReadOutputs());
        Set("RELEASE_TAG_OID", oid);
        ReleaseTags.Verify();
        Assert.AreEqual(expected, ReadOutputs());
        Set("RELEASE_TAG_OID", source);
        Reject(ReleaseTags.Verify);
        Set("RELEASE_TAG_OID", null);
        Manual("other");
        ReleaseTags.Prepare();
        Assert.AreNotEqual(oid, Git("rev-parse", "other/v0.1.0"));
        ReadOutputs();

        var current = Advance();
        Manual();
        Reject(ReleaseTags.Prepare);
        Reject(ReleaseTags.Verify);
        Set("KX_PLATFORM", "macos");
        ReleaseTags.Recheck();
        Assert.AreEqual(expected + "runner=macos-latest\n", ReadOutputs());
        Manual(resume: "true");
        ReleaseTags.Prepare();
        Assert.AreEqual(expected, ReadOutputs());
        Set("RELEASE_TAG_OID", oid);
        Set("RELEASE_SOURCE_SHA", source);
        ReleaseTags.Verify();
        Assert.AreEqual(expected, ReadOutputs());
        Set("RELEASE_SOURCE_SHA", current);
        Reject(ReleaseTags.Verify);
        Assert.AreEqual($"{oid}\trefs/tags/{Tag}", Git("ls-remote", "--refs", "origin", $"refs/tags/{Tag}"));
    }

    [TestMethod]
    public void RecoveryRequiresBothTheTriggeringAndCurrentMainHistory()
    {
        var earlier = Git("rev-parse", "HEAD");
        var later = Advance();
        Manual();
        ReleaseTags.Prepare();

        // A workflow triggered before the tag's source commit must not build that newer revision.
        Git("switch", "-q", "--detach", earlier);
        Set("GITHUB_SHA", earlier);
        Manual(resume: "true");
        Reject(ReleaseTags.Verify);

        // The original trigger must remain reachable from the live main branch.
        Git("switch", "-q", "main");
        Set("GITHUB_SHA", later);
        Git("push", "-q", "origin", $"+{earlier}:{Main}");
        Reject(ReleaseTags.Recheck);
    }

    [TestMethod]
    public void ForwardedPushMustMatchTheLiveAnnotationAndCommit()
    {
        Manual();
        ReleaseTags.Prepare();
        var oid = Git("rev-parse", Tag);
        var source = Git("rev-parse", "HEAD");
        var current = Advance();
        var forwarded = Forward(Tag);
        Reject(ReleaseTags.Prepare);
        Reject(ReleaseTags.Recheck);
        Set("RELEASE_TAG_OID", oid);
        Set("RELEASE_SOURCE_SHA", source);
        ReleaseTags.Verify();
        Set("RELEASE_SOURCE_SHA", current);
        Reject(ReleaseTags.Verify);
        Set("RELEASE_SOURCE_SHA", null);
        Set("RELEASE_TAG_OID", null);
        foreach (var field in new[] { "forced", "deleted", "created", "before", "after", "sha", "tag_oid" })
        {
            var modified = forwarded.DeepClone();
            modified["client_payload"]!["push"]![field] = field switch
            {
                "forced" or "deleted" => true,
                "created" => false,
                _ => current
            };
            Event("repository_dispatch", modified);
            Reject(ReleaseTags.Verify);
        }
        Event("repository_dispatch", forwarded);
        Git("tag", "-fa", Tag, "-m", "Replaced annotation", source);
        Git("push", "-q", "origin", $"+refs/tags/{Tag}");
        Reject(ReleaseTags.Verify);
        Manual(resume: "true");
        Set("RELEASE_TAG_OID", oid);
        Reject(ReleaseTags.Verify);
        Reject(ReleaseTags.Recheck);
    }

    [TestMethod]
    public void LightweightNestedRenamedAndOffMainTagsAreRejected()
    {
        Git("tag", "hello/v1.0.0");
        Git("tag", "-a", "hello/v1.2.0", "-m", "On main");
        Git("tag", "-a", "hello/v1.1.0", "-m", "Nested", "hello/v1.2.0");
        Git("tag", "hello/v1.3.0", "hello/v1.2.0");
        Git("switch", "-qc", "side");
        Git("commit", "--allow-empty", "-qm", "Outside main");
        Git("tag", "-a", "hello/v1.4.0", "-m", "On side branch");
        Git("switch", "-q", "main");
        Git("push", "-q", "origin", "--tags");
        Reject(() => Forward("hello/v1.0.0", "commit"));
        foreach (var version in new[] { "1.0.0", "1.1.0", "1.3.0", "1.4.0" })
        {
            Forward($"hello/v{version}");
            Reject(ReleaseTags.Verify);
            Manual(version: version, resume: "true");
            Reject(ReleaseTags.Verify);
            Reject(ReleaseTags.Recheck);
        }
    }

    private JsonObject Forward(string tag, string type = "tag")
    {
        var oid = Git("rev-parse", tag);
        var source = Git("rev-parse", $"{tag}^{{}}");
        var reference = $"refs/tags/{tag}";
        Set("GITHUB_REPOSITORY", "owner/repo");
        Set("GITHUB_REF", reference);
        Set("GITHUB_SHA", source);
        Event("push", new { @ref = reference, before = new string('0', 40), after = oid, created = true, deleted = false, forced = false });
        JsonNode? request = null;
        ReleaseTags.Forward((path, method, body) =>
        {
            if (method == "GET")
            {
                Assert.AreEqual($"repos/owner/repo/git/ref/tags/{tag}", path);
                return JsonSerializer.SerializeToElement(new { @object = new { type, sha = oid } });
            }
            Assert.AreEqual("POST", method);
            Assert.AreEqual("repos/owner/repo/dispatches", path);
            request = JsonSerializer.SerializeToNode(body);
            return default;
        });
        Assert.IsNotNull(request);
        Assert.AreEqual("product-tag-pushed", (string?)request["event_type"]);
        var dispatched = new JsonObject { ["action"] = "product-tag-pushed", ["client_payload"] = request["client_payload"]!.DeepClone() };
        Set("GITHUB_REF", Main);
        Set("GITHUB_SHA", Git("rev-parse", "HEAD"));
        Event("repository_dispatch", dispatched);
        return dispatched;
    }

    private string Advance()
    {
        Git("add", ".");
        Git("commit", "--allow-empty", "-qm", "Advance main");
        Git("push", "-q", "origin", "main");
        var sha = Git("rev-parse", "HEAD");
        Set("GITHUB_SHA", sha);
        return sha;
    }

    private static void Project(string name, bool packable = true)
    {
        Directory.CreateDirectory($"src/{name}");
        File.WriteAllText($"src/{name}/{name}.csproj", $"""
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup>
                <TargetFramework>net11.0</TargetFramework>
                <IsPackable>{packable}</IsPackable>
              </PropertyGroup>
            </Project>
            """);
    }

    private void Manual(string product = "hello", string version = "0.1.0", string resume = "false") =>
        Event("workflow_dispatch", new { @ref = "main", inputs = new { product, version, resume } });

    private void Event(string name, object payload)
    {
        Set("GITHUB_EVENT_NAME", name);
        File.WriteAllText(Actions.Required("GITHUB_EVENT_PATH"), JsonSerializer.Serialize(payload));
    }

    private static string ReadOutputs()
    {
        var path = Actions.Required("GITHUB_OUTPUT");
        var outputs = File.ReadAllText(path);
        File.Delete(path);
        return outputs;
    }

    private static string Git(params string[] args) => Command.Capture("git", args);

    private static void Reject(Action action) => Assert.ThrowsExactly<InvalidOperationException>(action);
}
