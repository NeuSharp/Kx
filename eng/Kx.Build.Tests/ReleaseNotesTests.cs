using System.Net;
using System.Text.Json;

namespace Kx.Build.Tests;

[TestClass]
public sealed class ReleaseNotesTests
{
    private const string Tag = "hello/v1.2.3";
    private const string Oid = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";
    private const string Commit = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb";
    private const string Verified = "✅ [Verified](https://github.com/NeuSharp/Kx/actions/runs/";

    [TestMethod]
    public void RecheckPreservesManualEditsAndExistingEvidenceAcrossRetries()
    {
        var notes = new Fixture().Run(recheck: false);
        Assert.IsNotNull(notes);
        Assert.Contains("Added package", notes);
        Assert.Contains($"| Linux | {Verified}123)", notes);
        Assert.Contains($"| Windows | {Verified}123)", notes);
        Assert.Contains("| macOS | ⚠️ [Deferred]", notes);
        Assert.Contains("5 minutes", notes);
        Assert.Contains("verify-platform.yml", notes);

        var fixture = new Fixture($"Before\r\n{notes}\nAfter  \n");
        fixture.Inputs["GITHUB_RUN_ID"] = "456";
        var updated = fixture.Run(recheck: true);
        Assert.IsNotNull(updated);
        Assert.StartsWith("Before\r\n", updated);
        Assert.EndsWith("\nAfter  \n", updated);
        Assert.Contains($"| macOS | {Verified}456)", updated);
        Assert.Contains($"| Linux | {Verified}123)", updated);
        Assert.DoesNotContain("Deferred", updated);
        Assert.IsNull(new Fixture(updated).Run(recheck: true));
        Assert.IsNull(new Fixture(updated).Run(recheck: false));
    }

    [TestMethod]
    public void PublicationReportsVerifiedMacOSAndOnlyChangesSinceThePreviousProductTag()
    {
        var fixture = new Fixture { Previous = "hello/v1.2.2" };
        fixture.Inputs["MACOS_STATUS"] = "verified";
        var notes = fixture.Run(recheck: false);
        Assert.IsNotNull(notes);
        Assert.Contains($"| macOS | {Verified}123)", notes);
        Assert.Contains("dotnet package add Kx.Hello --version 1.2.3", notes);
    }

    [TestMethod]
    public void LegacyReleaseOnlyRecordsThePlatformRechecked()
    {
        var fixture = new Fixture("Legacy notes");
        fixture.Inputs["KX_PLATFORM"] = "windows";
        var notes = fixture.Run(recheck: true);
        Assert.IsNotNull(notes);
        Assert.StartsWith("Legacy notes", notes);
        Assert.Contains($"| Windows | {Verified}123)", notes);
        Assert.Contains("| Linux | No recorded result |", notes);
        Assert.Contains("| macOS | No recorded result |", notes);
    }

    [TestMethod]
    [DataRow("MACOS_STATUS", "failed", false)]
    [DataRow("KX_PLATFORM", "unknown", true)]
    [DataRow("RELEASE_TAG_OID", Commit, true)]
    [DataRow("RELEASE_SOURCE_SHA", Oid, true)]
    [DataRow("GITHUB_RUN_ID", "123\n", false)]
    [DataRow("TAG", "hello/v1.2.4", false)]
    public void InvalidInputsOrTagDriftPreventWrites(string key, string value, bool recheck)
    {
        var fixture = new Fixture(recheck ? "" : null);
        fixture.Inputs[key] = value;
        fixture.ExpectRejection(recheck);
    }

    [TestMethod]
    public void RejectsAmbiguousTablesAndConcurrentEdits()
    {
        var notes = new Fixture().Run(recheck: false);
        Assert.IsNotNull(notes);
        new Fixture(notes.Replace(Oid, Commit, StringComparison.Ordinal)).ExpectRejection();
        new Fixture(notes + notes).ExpectRejection();
        new Fixture(notes.Replace("| macOS |", "| Linux |", StringComparison.Ordinal)).ExpectRejection();
        new Fixture("Original") { Edit = true }.ExpectRejection();
        new Fixture("") { Draft = true }.ExpectRejection();
        new Fixture("") { Prerelease = true }.ExpectRejection();
        new Fixture("") { ReleaseTag = "other/v1.2.3" }.ExpectRejection();
    }

    [TestMethod]
    public void MissingRecheckTargetAndFailedLookupNeverCreateReleases()
    {
        var missing = new Fixture();
        Assert.ThrowsExactly<HttpRequestException>(() => missing.Run(recheck: true));
        Assert.IsNull(missing.Written);
        var denied = new Fixture { Status = HttpStatusCode.Forbidden };
        Assert.ThrowsExactly<HttpRequestException>(() => denied.Run(recheck: false));
        Assert.IsNull(denied.Written);
    }

    private sealed class Fixture(string? existing = null)
    {
        internal Dictionary<string, string> Inputs { get; } = new(StringComparer.Ordinal)
        {
            ["GITHUB_SERVER_URL"] = "https://github.com",
            ["GITHUB_REPOSITORY"] = "NeuSharp/Kx",
            ["GITHUB_RUN_ID"] = "123",
            ["RELEASE_TAG_OID"] = Oid,
            ["RELEASE_SOURCE_SHA"] = Commit,
            ["TAG"] = Tag,
            ["PRODUCT"] = "hello",
            ["PACKAGE"] = "Kx.Hello",
            ["PACKAGE_VERSION"] = "1.2.3",
            ["MACOS_STATUS"] = "deferred",
            ["KX_PLATFORM"] = "macos"
        };

        internal string? Previous { get; init; }
        internal string ReleaseTag { get; init; } = Tag;
        internal bool Draft { get; init; }
        internal bool Prerelease { get; init; }
        internal bool Edit { get; init; }
        internal HttpStatusCode Status { get; init; } = HttpStatusCode.NotFound;
        internal string? Written { get; private set; }
        private int _reads;

        internal string? Run(bool recheck)
        {
            ReleaseNotes.Publish(recheck, key => Inputs[key], Git, Api);
            return Written;
        }

        internal void ExpectRejection(bool recheck = true)
        {
            Assert.ThrowsExactly<InvalidOperationException>(() => Run(recheck));
            Assert.IsNull(Written);
        }

        private (int, string) Git(string[] args)
        {
            switch (args[0])
            {
                case "describe":
                    Assert.Contains("hello/v[0-9]*", args);
                    return Previous is null ? (1, "") : (0, Previous);
                case "log":
                    Assert.Contains(Previous is null ? Commit : $"{Previous}..{Commit}", args);
                    Assert.Contains("src/Kx.Hello", args);
                    return (0, "- Added package (123abcd)");
                case "ls-remote":
                    return (0, $"{Oid}\trefs/tags/{Tag}\n{Commit}\trefs/tags/{Tag}^{{}}");
                default:
                    throw new AssertFailedException($"Unexpected git command {args[0]}");
            }
        }

        private JsonElement Api(string path, string method, object? data)
        {
            const string releases = "repos/NeuSharp/Kx/releases";
            if (method == "GET")
            {
                Assert.AreEqual($"{releases}/tags/hello%2Fv1.2.3", path);
                if (existing is null)
                {
                    throw new HttpRequestException("Lookup failed.", null, Status);
                }
                _reads++;
                return JsonSerializer.SerializeToElement(new
                {
                    id = 42,
                    tag_name = ReleaseTag,
                    draft = Draft,
                    prerelease = Prerelease,
                    body = Edit && _reads > 1 ? "Changed by maintainer" : existing
                });
            }

            Assert.IsNull(Written);
            var payload = JsonSerializer.SerializeToElement(data);
            if (existing is null)
            {
                Assert.AreEqual("POST", method);
                Assert.AreEqual(releases, path);
                Assert.AreEqual(Tag, payload.GetProperty("tag_name").GetString());
                Assert.AreEqual(Commit, payload.GetProperty("target_commitish").GetString());
            }
            else
            {
                Assert.AreEqual("PATCH", method);
                Assert.AreEqual($"{releases}/42", path);
                Assert.AreEqual(2, _reads);
            }
            Written = payload.GetProperty("body").GetString();
            return default;
        }
    }
}
