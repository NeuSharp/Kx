using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace Kx.Build;

internal static partial class Projects
{
    [GeneratedRegex(@"\AKx\.[A-Za-z][A-Za-z0-9]*(?:\.[A-Za-z0-9]+)*\z")]
    private static partial Regex ProjectName();

    private static string Scope(string name)
    {
        if (!ProjectName().IsMatch(name) || name.Equals("Kx.All", StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidOperationException($"Invalid or reserved project name: {name}");
        }
        return name[3..].Replace('.', '-').ToLowerInvariant();
    }

    private static string[] TrackedFiles(string root) =>
        Command.Capture("git", "-C", root, "ls-files", "-z", "--", "src", "tests", "eng")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);

    internal static void CheckSolution(string root = ".")
    {
        static bool IsProject(string file) => file.EndsWith(".csproj", StringComparison.Ordinal);

        var solution = Command.Capture("dotnet", "sln", Path.Join(root, "Kx.slnx"), "list")
            .Replace('\\', '/').Split('\n', StringSplitOptions.TrimEntries).Where(IsProject);
        if (!TrackedFiles(root).Where(IsProject).Order(StringComparer.Ordinal).SequenceEqual(solution.Order(StringComparer.Ordinal)))
        {
            throw new InvalidOperationException("Kx.slnx must contain all tracked projects under src, tests and eng exactly once.");
        }
    }

    private static Dictionary<string, string> Sources(IEnumerable<string> files)
    {
        var sources = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var path in files.Where(file => file.StartsWith("src/", StringComparison.Ordinal) &&
                                                file.EndsWith(".csproj", StringComparison.Ordinal)))
        {
            var name = Path.GetFileNameWithoutExtension(path);
            if (path != $"src/{name}/{name}.csproj" || !sources.TryAdd(Scope(name), path))
            {
                throw new InvalidOperationException($"Ambiguous project scope or unexpected project path: {path}");
            }
        }
        return sources.Count > 0 ? sources : throw new InvalidOperationException("No source projects found.");
    }

    // Query Release imports and conditions without restoring or building unrelated projects.
    private static (string Name, bool Packable, string[] References) Evaluate(string root, string path, bool test = false)
    {
        var json = Command.Capture("dotnet", "msbuild", Path.Join(root, path), "-nologo", "-p:Configuration=Release",
            "-getProperty:MSBuildProjectName,IsPackable,IsTestProject,PackageId", "-getItem:ProjectReference");
        using var result = JsonDocument.Parse(json);
        var properties = result.RootElement.GetProperty("Properties");
        string Get(string key) => properties.GetProperty(key).GetString()!;

        var name = Get("MSBuildProjectName");
        var packable = Get("IsPackable").Equals("true", StringComparison.OrdinalIgnoreCase);
        if (test != Get("IsTestProject").Equals("true", StringComparison.OrdinalIgnoreCase) ||
            (packable && (test || Get("PackageId") != name)))
        {
            throw new InvalidOperationException($"Invalid project type or package ID: {path}");
        }

        var references = result.RootElement.GetProperty("Items").GetProperty("ProjectReference").EnumerateArray()
            .Select(item => Path.GetRelativePath(root, item.GetProperty("FullPath").GetString()!).Replace('\\', '/'));
        return (name, packable, references.ToArray());
    }

    /// <summary>Resolve a release from its tracked library without evaluating unrelated projects or tests.</summary>
    internal static string Resolve(string key, string root = ".")
    {
        if (!Sources(TrackedFiles(root)).TryGetValue(key, out var path))
        {
            throw new InvalidOperationException($"Unknown product: {key}");
        }
        var project = Evaluate(root, path);
        return project.Packable ? project.Name : throw new InvalidOperationException($"Not a publishable project: {project.Name}");
    }

    private static Dictionary<string, Module> Discover(string root)
    {
        var tracked = TrackedFiles(root);
        var sources = Sources(tracked);
        var files = tracked.ToHashSet(StringComparer.Ordinal);
        var keys = sources.ToDictionary(entry => entry.Value, entry => entry.Key, StringComparer.Ordinal);
        var modules = new Dictionary<string, Module>(StringComparer.Ordinal);
        foreach (var (key, path) in sources)
        {
            var (name, packable, references) = Evaluate(root, path);
            var testPath = $"tests/{name}.Tests/{name}.Tests.csproj";
            if (!files.Remove(testPath))
            {
                throw new InvalidOperationException($"Missing test project: {testPath}");
            }
            var tests = Evaluate(root, testPath, test: true);
            if (!tests.References.Contains(path))
            {
                throw new InvalidOperationException($"Expected {testPath} to reference {path}.");
            }
            if (packable && !files.Contains($"tests/consumers/{name}.cs"))
            {
                throw new InvalidOperationException($"Missing installation example for {name}.");
            }

            string Key(string reference) => keys.TryGetValue(reference, out var dependency)
                ? dependency : throw new InvalidOperationException($"{name} references an unknown project: {reference}");
            modules.Add(key, new Module(name, packable, references.Select(Key).ToArray(),
                tests.References.Where(file => file != path).Select(Key).ToArray()));
        }
        if (files.Any(file => file.StartsWith("tests/", StringComparison.Ordinal) && file.EndsWith(".csproj", StringComparison.Ordinal)))
        {
            throw new InvalidOperationException("Found an unpaired test project.");
        }
        return modules;
    }

    // A resumed release must ignore later annotations, even on the same source commit.
    private static Dictionary<string, string> Versions(string root, string releaseTag)
    {
        var refs = Command.Capture("git", "-C", root, "for-each-ref", "--merged", "HEAD", "--sort=-version:refname",
            "--format=%(objecttype)%09%(*objecttype)%09%(refname:strip=2)%09%(tag)%09%(taggerdate:unix)", "refs/tags");
        var tags = new List<(string Name, long Time)>();
        foreach (var line in refs.Split('\n', StringSplitOptions.TrimEntries))
        {
            if (line.Split('\t') is ["tag", "commit", var name, var annotation, var time] && name == annotation)
            {
                tags.Add((name, long.Parse(time, CultureInfo.InvariantCulture)));
            }
        }

        var (release, cutoff) = tags.Find(tag => tag.Name == releaseTag);
        if (release is null)
        {
            throw new InvalidOperationException($"Missing release annotation: {releaseTag}");
        }
        var versions = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (name, time) in tags)
        {
            var match = ReleaseTags.TagPattern().Match(name);
            if (match.Success && time <= cutoff)
            {
                versions.TryAdd(match.Groups[1].Value, match.Groups[2].Value);
            }
        }
        return versions;
    }

    /// <summary>Pin each packable dependency to its highest reachable stable annotation at release time.</summary>
    internal static string DependencyVersions(string package, string version, string root = ".")
    {
        var sources = Sources(TrackedFiles(root));
        var key = Scope(package);
        if (!sources.TryGetValue(key, out var path) || Evaluate(root, path) is not { Packable: true } library || library.Name != package)
        {
            throw new InvalidOperationException($"Invalid package: {package}");
        }
        var versions = Versions(root, $"{key}/v{version}");
        var props = new XElement("Project");
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>(library.References);
        while (pending.TryDequeue(out var file))
        {
            if (!visited.Add(file))
            {
                continue;
            }
            if (file == path || !sources.ContainsValue(file))
            {
                throw new InvalidOperationException($"Unexpected dependency: {file}");
            }
            var (name, packable, references) = Evaluate(root, file);
            foreach (var reference in references)
            {
                pending.Enqueue(reference);
            }
            if (packable)
            {
                if (!versions.TryGetValue(Scope(name), out var resolved))
                {
                    throw new InvalidOperationException($"Publish dependency {name} before {package}.");
                }
                props.Add(new XElement("PropertyGroup", new XAttribute("Condition", $"'$(MSBuildProjectName)' == '{name}'"),
                    new XElement("Version", resolved)));
            }
        }
        return props.ToString();
    }
}
