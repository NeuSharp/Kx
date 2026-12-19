using System.Formats.Tar;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Kx.Build;

/// <summary>Runs pinned Linux tools in the isolated CI jobs that require them.</summary>
internal static class Checks
{
    private static readonly HttpClient Client = new();

    internal static void LintWorkflows() =>
        Run("actionlint", "rhysd/actionlint/releases/download/v1.7.12/actionlint_1.7.12_linux_amd64.tar.gz",
            "8aca8db96f1b94770f1b0d72b6dddcb1ebb8123cb3712530b08cc387b349a3d8");

    internal static void ScanHistory()
    {
        var source = Actions.Required("SOURCE");
        Actions.ValidateSha(source);
        Command.Run("git", "merge-base", "--is-ancestor", source, "HEAD");
        Run("gitleaks", "gitleaks/gitleaks/releases/download/v8.30.1/gitleaks_8.30.1_linux_x64.tar.gz",
            "551f6fc83ea457d62a0d98237cbad105af8d557003051f41f3e7ca7b3f2470eb",
            "git", ".", "--redact", "--no-banner", $"--log-opts={source}");
    }

    private static byte[] Download(string asset)
    {
        for (var attempt = 0; ; attempt++)
        {
            try
            {
                return Client.GetByteArrayAsync($"https://github.com/{asset}").GetAwaiter().GetResult();
            }
            catch (Exception error) when (attempt < 3 && error is HttpRequestException or TaskCanceledException)
            {
                Thread.Sleep(TimeSpan.FromSeconds(1 << attempt));
            }
        }
    }

    private static void Run(string name, string asset, string digest, params string[] args)
    {
        if (!OperatingSystem.IsLinux() || RuntimeInformation.ProcessArchitecture != Architecture.X64)
        {
            throw new PlatformNotSupportedException("This check requires a Linux x64 runner.");
        }
        var bytes = Download(asset);
        if (Convert.ToHexStringLower(SHA256.HashData(bytes)) != digest)
        {
            throw new InvalidDataException($"Checksum mismatch for {name}.");
        }

        using var gzip = new GZipStream(new MemoryStream(bytes), CompressionMode.Decompress);
        using var archive = new TarReader(gzip);
        while (archive.GetNextEntry() is { } entry)
        {
            if (entry.Name == name && entry.DataStream != null)
            {
                var path = Path.Combine(Actions.Required("RUNNER_TEMP"), name);
                using (var output = File.Open(path, FileMode.CreateNew))
                {
                    entry.DataStream.CopyTo(output);
                }
                File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserExecute);
                Command.Run(path, args);
                return;
            }
        }
        throw new InvalidDataException($"Missing {name} in the downloaded archive.");
    }
}
