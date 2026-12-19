namespace Kx.Build;

internal static class PlatformReport
{
    private const string Marker = "<!-- kx-platforms:";
    private const string End = "<!-- /kx-platforms -->";
    private const string Verified = "✅ [Verified](";

    /// <summary>Replace only this annotation's table, retaining existing proof on retries.</summary>
    internal static string Render(string notes, string oid, string repository, string runId, bool recheck, string result)
    {
        if (runId.Length == 0 || !runId.All(char.IsAsciiDigit))
        {
            throw new InvalidOperationException("Invalid workflow run ID.");
        }

        var run = $"{repository}/actions/runs/{runId}";
        var passed = $"{Verified}{run})";
        var results = new Dictionary<string, string>(StringComparer.Ordinal);
        if (recheck)
        {
            var label = result switch
            {
                "linux" => "Linux",
                "windows" => "Windows",
                "macos" => "macOS",
                _ => throw new InvalidOperationException("Unknown platform.")
            };
            results[label] = passed;
        }
        else
        {
            results["Linux"] = results["Windows"] = passed;
            results["macOS"] = result switch
            {
                "verified" => passed,
                "deferred" => $"⚠️ [Deferred]({run}) — no runner after 5 minutes. [Verify Platform]({repository}/actions/workflows/verify-platform.yml)",
                _ => throw new InvalidOperationException("Missing macOS result.")
            };
        }

        var start = $"{Marker}{oid} -->";
        var from = notes.IndexOf(Marker, StringComparison.Ordinal);
        var to = notes.IndexOf(End, StringComparison.Ordinal);
        var prefix = notes.Length == 0 ? "" : notes + "\n\n";
        var suffix = "";
        if (from >= 0 || to >= 0)
        {
            if (from < 0 || to <= from || !notes.AsSpan(from).StartsWith(start, StringComparison.Ordinal) ||
                notes.LastIndexOf(Marker, StringComparison.Ordinal) != from || notes.LastIndexOf(End, StringComparison.Ordinal) != to)
            {
                throw new InvalidOperationException("Mismatched or malformed platform report.");
            }

            prefix = notes[..from];
            suffix = notes[(to + End.Length)..];
            var lines = notes[from..to].ReplaceLineEndings("\n").Split('\n');
            foreach (var label in new[] { "Linux", "Windows", "macOS" })
            {
                var key = $"| {label} | ";
                var row = lines.Single(line => line.StartsWith(key, StringComparison.Ordinal));
                if (row.Length <= key.Length + 2 || !row.EndsWith(" |", StringComparison.Ordinal))
                {
                    throw new InvalidOperationException($"Invalid platform row for {label}.");
                }

                var status = row[key.Length..^2];
                if (!results.ContainsKey(label) || status.StartsWith(Verified, StringComparison.Ordinal))
                {
                    results[label] = status;
                }
            }
        }

        string Status(string label) => results.GetValueOrDefault(label, "No recorded result");

        return $"""
            {prefix}{start}
            ### Platform verification

            | Platform | .NET 11 installation |
            | --- | --- |
            | Linux | {Status("Linux")} |
            | Windows | {Status("Windows")} |
            | macOS | {Status("macOS")} |
            {End}{suffix}
            """;
    }
}
