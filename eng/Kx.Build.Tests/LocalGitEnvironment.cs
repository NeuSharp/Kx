namespace Kx.Build.Tests;

/// <summary>Keep fixture commands local and independent of user settings and inherited hook inputs.</summary>
internal sealed class LocalGitEnvironment : IDisposable
{
    private readonly Dictionary<string, string?> _original = new(StringComparer.Ordinal);
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("kx-git-");

    internal string Root => _directory.FullName;

    internal LocalGitEnvironment()
    {
        var variables = Command.Capture("git", "rev-parse", "--local-env-vars");
        foreach (var name in variables.Split('\n', StringSplitOptions.TrimEntries))
        {
            Set(name, null);
        }
        Set("GIT_ALLOW_PROTOCOL", "file");
        Set("GIT_CONFIG_NOSYSTEM", "1");
        Set("GIT_CONFIG_GLOBAL", Path.Join(Root, ".gitconfig"));
        Set("GIT_TEMPLATE_DIR", null);
    }

    internal void Set(string name, string? value)
    {
        _original.TryAdd(name, Environment.GetEnvironmentVariable(name));
        Environment.SetEnvironmentVariable(name, value);
    }

    public void Dispose()
    {
        foreach (var (key, value) in _original)
        {
            Environment.SetEnvironmentVariable(key, value);
        }
        if (OperatingSystem.IsWindows())
        {
            foreach (var file in _directory.EnumerateFiles("*", SearchOption.AllDirectories))
            {
                file.Attributes &= ~FileAttributes.ReadOnly;
            }
        }
        _directory.Delete(recursive: true);
    }
}
