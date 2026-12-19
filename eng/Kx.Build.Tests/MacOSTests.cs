using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kx.Build.Tests;

[TestClass]
public sealed class MacOSTests
{
    private static readonly string Sha = new('a', 40);

    [TestMethod]
    public void WaitsForDispatchMetadataAndRequiresTheCorrectWorkflowRevisionAndParent()
    {
        var run = new JsonObject
        {
            ["path"] = ".github/workflows/build.yml",
            ["event"] = "workflow_dispatch",
            ["run_attempt"] = 1,
            ["head_sha"] = Sha,
            ["display_title"] = "macOS · Kx.Hello 0.1.0 · run 123",
        };
        var snapshots = new Queue<JsonObject>([[], new() { ["display_title"] = "Verify NuGet package" }, run]);
        MacOS.VerifyWorker(() => JsonSerializer.SerializeToElement(snapshots.Dequeue()), Sha, 123,
            delay => Assert.AreEqual(TimeSpan.FromSeconds(3), delay));
        Assert.IsEmpty(snapshots);

        foreach (var (key, value) in new JsonObject
        {
            ["head_sha"] = new string('b', 40),
            ["display_title"] = null,
            ["run_attempt"] = 2,
            ["path"] = ".github/workflows/ci.yml",
            ["event"] = "push",
        })
        {
            var other = run.DeepClone();
            other[key] = value?.DeepClone();
            Reject(other, 123);
        }

        Reject(run, 23);
        static void Reject(JsonNode run, long parent)
        {
            var response = JsonSerializer.SerializeToElement(run);
            Assert.ThrowsExactly<InvalidOperationException>(() => MacOS.VerifyWorker(() => response, Sha, parent, _ => { }));
        }
    }

    [TestMethod]
    public void RequiresAnUnexpiredArtifactFromTheMatchingParentRevision()
    {
        const string name = "nuget-Kx.Hello-0.1.0";
        var run = new JsonObject
        {
            ["path"] = ".github/workflows/ci.yml",
            ["head_sha"] = Sha,
            ["head_branch"] = "main",
            ["head_repository"] = new JsonObject { ["full_name"] = "NeuSharp/Kx" },
        };
        var artifact = new JsonObject
        {
            ["workflow_run"] = new JsonObject { ["id"] = 123 },
            ["expired"] = false,
            ["name"] = name,
        };
        void Check() => MacOS.CheckParent(JsonSerializer.SerializeToElement(run), JsonSerializer.SerializeToElement(artifact),
            123, "NeuSharp/Kx", Sha, "main", name);

        Check();
        run["path"] = ".github/workflows/release.yml";
        Check();
        foreach (var (node, key) in new (JsonNode, string)[]
        {
            (run, "head_sha"), (run, "head_branch"), (run, "path"), (run["head_repository"]!, "full_name"), (artifact, "name"),
        })
        {
            var original = node[key];
            node[key] = "unexpected";
            Assert.ThrowsExactly<InvalidOperationException>(Check);
            node[key] = original;
        }

        artifact["expired"] = true;
        Assert.ThrowsExactly<InvalidOperationException>(Check);
        artifact["expired"] = false;
        artifact["workflow_run"]!["id"] = 456;
        Assert.ThrowsExactly<InvalidOperationException>(Check);
    }

    private static JsonObject Job(string status = "queued", string? conclusion = null, bool assigned = false) => new()
    {
        ["name"] = "macOS consumer",
        ["labels"] = new JsonArray("macos-latest"),
        ["id"] = 75,
        ["run_attempt"] = 1,
        ["runner_id"] = assigned ? 1 : null,
        ["runner_name"] = assigned ? "mac" : null,
        ["steps"] = assigned ? new JsonArray(new JsonObject()) : new JsonArray(),
        ["status"] = status,
        ["conclusion"] = conclusion,
        ["created_at"] = "2026-12-18T17:12:57Z",
        ["started_at"] = "2026-12-18T17:12:57Z",
    };

    private static JsonObject Cancelled()
    {
        var job = Job("completed", "cancelled");
        job["runner_id"] = 0;
        job["runner_name"] = "";
        return job;
    }

    private static string? Simulate(Func<int, bool, JsonObject[]> state, Action<int>? cancel = null, bool cleanup = false)
    {
        var seconds = 0;
        var requested = false;
        JsonElement Read()
        {
            JsonObject[] jobs = [new() { ["name"] = "pack", ["conclusion"] = "skipped" }, .. state(seconds, requested)];
            return JsonSerializer.SerializeToElement(new { jobs, total_count = jobs.Length });
        }

        void Cancel()
        {
            Assert.IsFalse(requested);
            Assert.IsNotNull(cancel);
            requested = true;
            cancel(seconds);
        }

        return MacOS.Observe(Read, Cancel, cleanup, () => TimeSpan.FromSeconds(seconds), delay => seconds += (int)delay.TotalSeconds);
    }

    [TestMethod]
    public void CleanupCancelsOnlyIdleWorkersAndNeverReportsAResult()
    {
        var count = 0;
        Assert.IsNull(Simulate((_, _) => [Job()], _ => count++, cleanup: true));
        Assert.AreEqual(1, count);
        Assert.IsNull(Simulate((_, _) => [Job("in_progress", assigned: true)], cleanup: true));
        Assert.IsNull(Simulate((_, _) => [Job("completed", "success", true)], cleanup: true));
    }

    [TestMethod]
    public void RequiresFiveContinuousMinutesOfQueueTimeAndConfirmedCancellation()
    {
        var status = Simulate((time, requested) => time < 20 ? [] : [requested && time >= 340 ? Cancelled() : Job()],
            time => Assert.AreEqual(320, time));
        Assert.AreEqual("deferred", status);

        status = Simulate((time, requested) => [requested ? Cancelled() : Job(time == 290 ? "waiting" : "queued")],
            time => Assert.AreEqual(600, time));
        Assert.AreEqual("deferred", status);
    }

    [TestMethod]
    public void WaitsForExecutionEvenWhenItExceedsTheQueueLimit()
    {
        var status = Simulate((time, _) => [time switch
        {
            < 290 => Job(),
            < 620 => Job("in_progress", assigned: true),
            _ => Job("completed", "success", true),
        }]);
        Assert.AreEqual("verified", status);
    }

    [TestMethod]
    public void RejectsExternalCancellationAndRacesWithRunnerAssignment()
    {
        Reject((_, _) => [Cancelled()], "cancelled");
        var withSteps = Cancelled();
        withSteps["steps"] = new JsonArray(new JsonObject());
        var withRunner = Cancelled();
        withRunner["runner_id"] = 4;
        foreach (var job in new[] { Job("completed", "cancelled", true), withSteps, withRunner })
        {
            Reject((_, requested) => [requested ? job : Job()], "cancelled", _ => { });
        }

        Reject((time, requested) => [!requested ? Job() : time == 310 ? Job("in_progress", assigned: true) : Cancelled()],
            "cancelled", _ => { });
        Assert.ThrowsExactly<HttpRequestException>(() => Simulate((_, _) => [Job()], _ => throw new HttpRequestException("403")));
    }

    [TestMethod]
    public void RejectsFailuresTimeoutsIncompleteResponsesAndReplacedRuns()
    {
        foreach (var result in new[] { "failure", "timed_out", "skipped", "neutral" })
        {
            Reject((_, _) => [Job("completed", result, true)], result);
        }

        var incomplete = JsonSerializer.SerializeToElement(new { jobs = new[] { Job() }, total_count = 2 });
        Assert.ThrowsExactly<InvalidOperationException>(() =>
            MacOS.Observe(() => incomplete, () => Assert.Fail(), false, () => TimeSpan.Zero, _ => Assert.Fail()));
        Reject((_, _) => [], "Unexpected");
        Reject((_, _) => [Job(), Job()], "Unexpected");
        var replacement = Job();
        replacement["id"] = 76;
        Reject((time, _) => [time == 0 ? Job() : replacement], "Unexpected");
        var rerun = Job();
        rerun["run_attempt"] = 2;
        Reject((_, _) => [rerun], "Unexpected");
        var ambiguous = Job();
        ambiguous.Remove("runner_name");
        Reject((_, _) => [ambiguous], "Timed out");
        Reject((_, _) => [Job()], "Timed out", _ => { });
    }

    private static void Reject(Func<int, bool, JsonObject[]> state, string expected, Action<int>? cancel = null)
    {
        var error = Assert.ThrowsExactly<InvalidOperationException>(() => Simulate(state, cancel));
        Assert.Contains(expected, error.Message);
    }
}
