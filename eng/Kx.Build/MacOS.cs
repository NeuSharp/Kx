using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Text.Json;

namespace Kx.Build;

internal static class MacOS
{
    private static readonly TimeSpan QueueLimit = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan Poll = TimeSpan.FromSeconds(10);

    internal static void Monitor() => Watch(cleanup: false);

    internal static void Cleanup() => Watch(cleanup: true);

    internal static void VerifyParent()
    {
        var parent = RequiredId("PARENT");
        var artifact = RequiredId("ARTIFACT");
        var package = Actions.Required("PACKAGE");
        var version = Actions.Required("PACKAGE_VERSION");
        Actions.ValidatePackage(package, version);
        var repository = Actions.Required("GITHUB_REPOSITORY");
        var api = $"repos/{repository}/actions";
        CheckParent(Read($"{api}/runs/{parent}"), Read($"{api}/artifacts/{artifact}"),
            parent, repository, Actions.Required("GITHUB_SHA"), Actions.Required("GITHUB_REF_NAME"), $"nuget-{package}-{version}");
    }

    internal static void CheckParent(JsonElement run, JsonElement artifact, long parent, string repository,
        string sha, string branch, string artifactName)
    {
        if (Text(run, "head_sha") != sha || Text(run, "head_branch") != branch ||
            Text(run.GetProperty("head_repository"), "full_name") != repository ||
            Text(run, "path") is not (".github/workflows/ci.yml" or ".github/workflows/release.yml"))
        {
            throw new InvalidOperationException("The parent workflow does not match this revision.");
        }

        if (artifact.GetProperty("workflow_run").GetProperty("id").GetInt64() != parent ||
            artifact.GetProperty("expired").GetBoolean() || Text(artifact, "name") != artifactName)
        {
            throw new InvalidOperationException("The package artifact does not match the parent workflow.");
        }
    }

    private static long RequiredId(string variable) =>
        long.TryParse(Actions.Required(variable), NumberStyles.None, CultureInfo.InvariantCulture, out var id) && id > 0
            ? id : throw new InvalidOperationException($"Invalid {variable}.");

    private static void Watch(bool cleanup)
    {
        var repository = Actions.Required("GITHUB_REPOSITORY");
        var api = $"repos/{repository}/actions";
        var parent = RequiredId("GITHUB_RUN_ID");
        var worker = cleanup ? RequiredId("WORKER") : Actions.Api($"{api}/workflows/build.yml/dispatches", "POST", new
        {
            @ref = Actions.Required("WORKFLOW_REF"),
            inputs = new
            {
                parent_run_id = parent.ToString(CultureInfo.InvariantCulture),
                artifact_id = RequiredId("ARTIFACT_ID").ToString(CultureInfo.InvariantCulture),
                package = Actions.Required("PACKAGE"),
                version = Actions.Required("PACKAGE_VERSION"),
            },
        }).GetProperty("workflow_run_id").GetInt64();
        if (worker <= 0 || worker == parent)
        {
            throw new InvalidOperationException("Missing unique macOS workflow run ID.");
        }

        var url = $"{Actions.Required("GITHUB_SERVER_URL")}/{repository}/actions/runs/{worker}";
        Console.WriteLine($"Monitoring {url}");
        if (!cleanup)
        {
            Actions.Output("worker", worker.ToString(CultureInfo.InvariantCulture));
        }

        // A branch may move after dispatch. Verify the workflow revision before any cancellation.
        var run = $"{api}/runs/{worker}";
        VerifyWorker(() => Read(run), Actions.Required("WORKFLOW_SHA"), parent, Thread.Sleep);
        var timer = Stopwatch.StartNew();
        var status = Observe(() => Read($"{run}/jobs"),
            () => Actions.Api($"{run}/cancel", "POST", new { }, HttpStatusCode.Accepted),
            cleanup, () => timer.Elapsed, Thread.Sleep);
        if (status is null)
        {
            return;
        }

        if (status == "deferred")
        {
            Console.WriteLine("::warning::macOS was unassigned for five minutes. Installation verification is pending.");
        }

        File.AppendAllText(Actions.Required("GITHUB_STEP_SUMMARY"), $"[macOS installation]({url}) — **{status}**\n");
        Actions.Output("status", status);
    }

    // Newly dispatched runs may not be readable yet. Never retry a dispatch or cancellation.
    private static JsonElement Read(string path)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return Actions.Api(path);
            }
            catch (HttpRequestException error) when (attempt < 2 && error.StatusCode is HttpStatusCode.NotFound or >= HttpStatusCode.InternalServerError)
            {
                Thread.Sleep(TimeSpan.FromSeconds(2));
            }
        }
    }

    private static string? Text(JsonElement item, string key) =>
        item.TryGetProperty(key, out var value) ? value.GetString() : null;

    private static bool FirstAttempt(JsonElement item) =>
        item.TryGetProperty("run_attempt", out var attempt) && attempt.ValueKind == JsonValueKind.Number && attempt.GetInt32() == 1;

    internal static void VerifyWorker(Func<JsonElement> read, string sha, long parent, Action<TimeSpan> wait)
    {
        Actions.ValidateSha(sha);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(parent);

        // The run name can appear several seconds after the dispatch response.
        for (var attempt = 0; ; attempt++)
        {
            var run = read();
            var mismatch = run switch
            {
                _ when Text(run, "path") != ".github/workflows/build.yml" => "path",
                _ when Text(run, "event") != "workflow_dispatch" => "event",
                _ when !FirstAttempt(run) => "run_attempt",
                _ when Text(run, "head_sha") != sha => "head_sha",
                _ when Text(run, "display_title")?.EndsWith($" · run {parent}", StringComparison.Ordinal) != true => "display_title",
                _ => null,
            };
            if (mismatch is null)
            {
                return;
            }

            if (attempt == 10)
            {
                throw new InvalidOperationException($"Dispatched macOS workflow does not match this revision and parent ({mismatch}).");
            }

            wait(TimeSpan.FromSeconds(3));
        }
    }

    // GitHub can set started_at before assigning a runner. Missing fields are inconclusive.
    private static bool Unassigned(JsonElement job) =>
        job.TryGetProperty("runner_id", out var id) && (id.ValueKind == JsonValueKind.Null || id.GetInt64() == 0) &&
        job.TryGetProperty("runner_name", out var name) && string.IsNullOrEmpty(name.GetString()) &&
        job.TryGetProperty("steps", out var steps) && steps.ValueKind == JsonValueKind.Array && steps.GetArrayLength() == 0;

    private static JsonElement FindJob(JsonElement response, long? id, bool allowDelay)
    {
        var jobs = response.GetProperty("jobs");
        if (jobs.GetArrayLength() != response.GetProperty("total_count").GetInt32())
        {
            throw new InvalidOperationException("Incomplete macOS job list.");
        }

        var matches = jobs.EnumerateArray().Where(job => Text(job, "name") == "macOS consumer").ToArray();
        var unexpected = jobs.EnumerateArray().Any(job => Text(job, "name") != "macOS consumer" && Text(job, "conclusion") != "skipped");
        if (matches.Length == 0 && allowDelay && !unexpected)
        {
            return default;
        }

        if (unexpected || matches is not [var match] || !FirstAttempt(match) ||
            !match.GetProperty("labels").EnumerateArray().Any(label => label.ValueEquals("macos-latest")) ||
            !match.GetProperty("id").TryGetInt64(out var jobId) || jobId <= 0 || (id.HasValue && id != jobId))
        {
            throw new InvalidOperationException("Unexpected jobs or attempt in the isolated macOS run.");
        }

        return match;
    }

    /// <summary>Defers only after confirming cancellation of a continuously unassigned job.</summary>
    internal static string? Observe(Func<JsonElement> read, Action cancel, bool cleanup, Func<TimeSpan> elapsed, Action<TimeSpan> wait)
    {
        long? jobId = null;
        TimeSpan? queuedSince = null;
        var cancelRequested = false;
        var assigned = false;
        for (; elapsed() < TimeSpan.FromMinutes(23); wait(Poll))
        {
            var job = FindJob(read(), jobId, jobId is null && elapsed() < TimeSpan.FromMinutes(1));
            if (job.ValueKind == JsonValueKind.Undefined)
            {
                continue;
            }

            jobId = job.GetProperty("id").GetInt64();
            var status = Text(job, "status");
            assigned |= status == "in_progress" || !Unassigned(job);
            if (cleanup)
            {
                if (status == "queued" && !assigned)
                {
                    cancel();
                }

                return null;
            }

            if (status == "completed")
            {
                return Text(job, "conclusion") switch
                {
                    "success" => "verified",
                    "cancelled" when cancelRequested && !assigned => "deferred",
                    var result => throw new InvalidOperationException($"macOS job {jobId} concluded {result}."),
                };
            }

            if (status == "queued" && !assigned && !cancelRequested)
            {
                queuedSince ??= elapsed();
                if (elapsed() - queuedSince >= QueueLimit)
                {
                    cancel();
                    cancelRequested = true;
                }
            }
            else
            {
                queuedSince = null;
            }
        }

        throw new InvalidOperationException("Timed out without a confirmed macOS result.");
    }
}
