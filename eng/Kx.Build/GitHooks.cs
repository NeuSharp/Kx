namespace Kx.Build;

/// <summary>Verifies the staged tree and each outgoing revision in isolated local repositories.</summary>
internal static class GitHooks
{
    internal const string BaseVariable = "KX_VERIFY_BASE";
    internal const string ReceiptVariable = "KX_VERIFY_RECEIPT";
    private const string Project = "eng/Kx.Build";
    private static readonly string[] Events = ["pre-commit", "prepare-commit-msg", "pre-push"];

    internal static void Install()
    {
        // Older Git versions accept hook configuration but never execute it.
        Command.Capture("git", "-c", "hook.kx-probe.event=kx-check", "-c", "hook.kx-probe.command=dotnet",
            "hook", "list", "--allow-unknown-hook-name", "kx-check");
        foreach (var name in Events)
        {
            var key = $"hook.kx-{name}";
            Command.Run("git", "config", "--local", "--replace-all", $"{key}.command", $"dotnet run --project {Project} -- hook {name}");
            Command.Run("git", "config", "--local", "--replace-all", $"{key}.event", name);
            Command.Run("git", "config", "--local", "--replace-all", $"{key}.enabled", "true");
            if (!Command.Capture("git", "hook", "list", name).Split('\n', StringSplitOptions.TrimEntries).Contains($"kx-{name}"))
            {
                throw new InvalidOperationException($"Git did not activate {name}.");
            }
            Console.WriteLine($"Installed {name}.");
        }
    }

    internal static void Run(string name)
    {
        switch (name)
        {
            case "pre-commit":
            case "prepare-commit-msg":
                VerifyIndex(name == "pre-commit");
                break;
            case "pre-push":
                foreach (var (commit, previous) in Updates(Console.In))
                {
                    var revision = Command.Capture("git", "rev-parse", "--verify", $"{commit}^{{commit}}");
                    var comparison = previous.All(c => c == '0') ? "refs/remotes/origin/main" : previous;
                    var (code, basis) = Command.TryCapture("git", "merge-base", comparison, revision);
                    VerifySnapshot(revision, code == 0 ? basis : null, staged: false);
                }
                break;
            default:
                throw new ArgumentException("Unknown Git event.", nameof(name));
        }
    }

    internal static IEnumerable<(string Commit, string Previous)> Updates(TextReader input)
    {
        while (input.ReadLine() is { } line)
        {
            if (line.Split(' ') is not [_, var commit, _, var previous])
            {
                throw new InvalidDataException("Invalid pre-push update.");
            }
            if (commit.Length != 40 || previous.Length != 40 || !commit.All(char.IsAsciiHexDigitLower) || !previous.All(char.IsAsciiHexDigitLower))
            {
                throw new InvalidDataException("Invalid Git object ID in pre-push update.");
            }
            if (!commit.All(c => c == '0'))
            {
                yield return (commit, previous);
            }
        }
    }

    private static void VerifyIndex(bool first)
    {
        var receipt = Command.Capture("git", "rev-parse", "--git-path", "kx-verified-tree");
        var verified = !first && File.Exists(receipt) ? File.ReadAllText(receipt) : null;
        File.Delete(receipt);
        Command.Run("git", "diff", "--cached", "--check");
        var tree = Command.Capture("git", "write-tree");
        if (tree != verified)
        {
            var (code, head) = Command.TryCapture("git", "rev-parse", "--verify", "--quiet", "HEAD");
            VerifySnapshot(tree, code == 0 ? head : null, staged: true);
        }
        if (first)
        {
            File.WriteAllText(receipt, tree);
        }
    }

    // Use a private index and HEAD so MSBuild and Source Link see the exact revision under test.
    private static void VerifySnapshot(string id, string? basis, bool staged)
    {
        Console.WriteLine($"Verifying Git snapshot {id}.");
        var objects = Command.Capture("git", "rev-parse", "--path-format=absolute", "--git-path", "objects");
        var environment = new Dictionary<string, string?>();
        foreach (var variable in Command.Capture("git", "rev-parse", "--local-env-vars").Split('\n', StringSplitOptions.TrimEntries))
        {
            environment[variable] = null;
        }
        var scratch = Directory.CreateTempSubdirectory("kx-verify-");
        try
        {
            var source = scratch.CreateSubdirectory("source").FullName;
            void Git(params string[] args) => Command.Execute("git", source, environment, args);
            Git("init", "--quiet");
            File.WriteAllText(Path.Join(source, ".git", "objects", "info", "alternates"), objects + "\n");
            Git("remote", "add", "origin", "https://github.com/NeuSharp/Kx.git");
            if (staged)
            {
                Git("read-tree", id);
                Git("checkout-index", "--all");
                Git("-c", "user.name=Kx", "-c", "user.email=build@localhost", "-c", "commit.gpgSign=false",
                    "commit", "--quiet", "--allow-empty", "-m", "Staged snapshot");
            }
            else
            {
                Git("checkout", "--quiet", "--detach", id);
            }

            var proof = Path.Join(scratch.FullName, "verified");
            environment[BaseVariable] = basis;
            environment[ReceiptVariable] = proof;
            Command.Execute("dotnet", source, environment, "run", "--project", Project, "--", "Verify");
            if (!File.Exists(proof))
            {
                throw new InvalidOperationException("NUKE did not complete verification.");
            }
        }
        finally
        {
            if (OperatingSystem.IsWindows())
            {
                foreach (var file in scratch.EnumerateFiles("*", SearchOption.AllDirectories))
                {
                    file.Attributes &= ~FileAttributes.ReadOnly;
                }
            }
            scratch.Delete(recursive: true);
        }
    }
}
