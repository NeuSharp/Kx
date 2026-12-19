using System.Diagnostics;

namespace Kx.Build;

/// <summary>Passes arguments directly to child processes without consuming Git hook input.</summary>
internal static class Command
{
    internal static void Run(string tool, params string[] args) =>
        Start(tool, args, capture: false);

    internal static void Execute(string tool, string directory, IDictionary<string, string?> environment, params string[] args) =>
        Start(tool, args, capture: false, directory: directory, environment: environment);

    internal static string Capture(string tool, params string[] args) =>
        Start(tool, args, capture: true).Output;

    internal static (int ExitCode, string Output) TryCapture(string tool, params string[] args) =>
        Start(tool, args, capture: true, check: false);

    private static (int ExitCode, string Output) Start(string tool, string[] args, bool capture, bool check = true,
        string? directory = null, IDictionary<string, string?>? environment = null)
    {
        var start = new ProcessStartInfo(tool)
        {
            WorkingDirectory = directory ?? Environment.CurrentDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = capture,
            RedirectStandardError = capture,
        };
        foreach (var argument in args)
        {
            start.ArgumentList.Add(argument);
        }

        if (environment != null)
        {
            foreach (var (key, value) in environment)
            {
                start.Environment[key] = value;
            }
        }

        using var process = Process.Start(start) ?? throw new InvalidOperationException($"Cannot start {tool}.");
        process.StandardInput.Close();
        var error = capture ? process.StandardError.ReadToEndAsync() : null;
        var output = capture ? process.StandardOutput.ReadToEnd().TrimEnd('\r', '\n') : "";
        process.WaitForExit();
        var diagnostic = error?.GetAwaiter().GetResult().TrimEnd();
        if (check && process.ExitCode != 0)
        {
            throw new InvalidOperationException($"{tool} {args.FirstOrDefault()} failed with exit code {process.ExitCode}. {diagnostic}");
        }

        return (process.ExitCode, output);
    }
}
