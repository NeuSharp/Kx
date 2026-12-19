using System.Text.RegularExpressions;

namespace Kx.Build;

internal sealed record ProjectPlan(string Package, bool Packable, string Dependencies);

internal static partial class Projects
{
    internal sealed record Module(string Name, bool Packable, string[] Dependencies, string[] TestDependencies);

    [GeneratedRegex(@"\A(?:\[(?<scope>[a-z][a-z0-9-]*)\])+ +[^\s\[][^\r\n]*\z")]
    private static partial Regex PullRequestTitle();

    /// <summary>Keep both owners of renamed files and preserve paths containing spaces or newlines.</summary>
    internal static string[] Changes(string? baseSha, string root = ".")
    {
        if (string.IsNullOrEmpty(baseSha) || baseSha.All(c => c == '0'))
        {
            return [];
        }
        Actions.ValidateSha(baseSha);
        return Command.Capture("git", "-C", root, "diff", "--name-only", "--no-renames", "-z", baseSha, "HEAD", "--")
            .Split('\0', StringSplitOptions.RemoveEmptyEntries);
    }

    private static bool Markdown(string file) => file.EndsWith(".md", StringComparison.OrdinalIgnoreCase);

    internal static bool DocsOnly(IReadOnlyList<string> files) => files.Count > 0 && files.All(Markdown);

    /// <summary>Validate declared scopes against the diff and include affected dependents.</summary>
    internal static IReadOnlyList<ProjectPlan> Plan(string? baseSha, string? title, string root = ".")
    {
        var files = Changes(baseSha, root);
        return DocsOnly(files) ? [] : Select(Discover(root), files, title);
    }

    /// <summary>Treat each explicitly selected project as a source change for local validation.</summary>
    internal static IReadOnlyList<ProjectPlan> Select(string[] keys, string root = ".")
    {
        var modules = Discover(root);
        var requested = ValidateScopes(keys, modules);
        return Affected(modules, requested.Contains("all") ? modules.Keys : requested, requested);
    }

    private static HashSet<string> ValidateScopes(IEnumerable<string> keys, Dictionary<string, Module> modules)
    {
        var requested = keys.ToHashSet(StringComparer.Ordinal);
        foreach (var key in requested)
        {
            if (key != "all" && !modules.ContainsKey(key))
            {
                throw new InvalidOperationException($"Unknown project scope [{key}]");
            }
        }
        return requested;
    }

    internal static ProjectPlan[] Select(Dictionary<string, Module> modules, IReadOnlyList<string> files, string? title)
    {
        if (DocsOnly(files))
        {
            return [];
        }
        HashSet<string>? requested = null;
        if (title is not null)
        {
            var match = PullRequestTitle().Match(title);
            if (!match.Success)
            {
                throw new InvalidOperationException("Use [module] Summary, [one][two] Summary or [all] Summary.");
            }
            requested = ValidateScopes(match.Groups["scope"].Captures.Select(capture => capture.Value), modules);
        }

        var owners = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (key, module) in modules)
        {
            owners.Add($"src/{module.Name}/", key);
            owners.Add($"tests/{module.Name}.Tests/", key);
            owners.Add($"tests/consumers/{module.Name}.cs", key);
        }

        var direct = new HashSet<string>(StringComparer.Ordinal);
        var changed = new HashSet<string>(StringComparer.Ordinal);
        var shared = files.Count == 0;
        foreach (var file in files.Where(file => !Markdown(file)))
        {
            var parts = file.Split('/', 3);
            var folder = parts.Length == 3 ? $"{parts[0]}/{parts[1]}/" : file;
            if (!owners.TryGetValue(folder, out var key) && !owners.TryGetValue(file, out key))
            {
                shared = true;
                continue;
            }
            direct.Add(key);
            if (file.StartsWith("src/", StringComparison.Ordinal))
            {
                changed.Add(key);
            }
        }

        var all = requested?.Contains("all") == true;
        if (requested is not null && !all)
        {
            if (shared)
            {
                throw new InvalidOperationException("Shared or unrecognized changes require [all].");
            }
            if (!direct.IsSubsetOf(requested))
            {
                throw new InvalidOperationException($"Missing project scopes: [{string.Join("][", direct.Except(requested))}]");
            }
        }
        return Affected(modules, shared || all ? modules.Keys : requested ?? direct, changed);
    }

    private static ProjectPlan[] Affected(Dictionary<string, Module> modules, IEnumerable<string> initial, IEnumerable<string> changed)
    {
        // Only production changes propagate. Test and consumer edits have no downstream API impact.
        var dependents = modules.SelectMany(pair => pair.Value.Dependencies.Select(dependency => (dependency, pair.Key)))
            .ToLookup(edge => edge.dependency, edge => edge.Key);
        var affected = Traverse(changed, key => dependents[key]).ToHashSet(StringComparer.Ordinal);
        var selected = initial.ToHashSet(StringComparer.Ordinal);
        foreach (var (key, module) in modules)
        {
            if (affected.Contains(key) || affected.Overlaps(module.TestDependencies))
            {
                selected.Add(key);
            }
        }
        if (selected.Count == 0)
        {
            throw new InvalidOperationException("No projects selected for a code change.");
        }

        ProjectPlan PlanModule(Module module)
        {
            var packages = Traverse(module.Dependencies, key => modules[key].Dependencies)
                .Select(key => modules[key]).Where(project => project.Packable).Select(project => project.Name);
            return new ProjectPlan(module.Name, module.Packable, string.Join(' ', packages));
        }
        return modules.Where(pair => selected.Contains(pair.Key)).Select(pair => PlanModule(pair.Value)).ToArray();
    }

    private static IEnumerable<string> Traverse(IEnumerable<string> initial, Func<string, IEnumerable<string>> neighbors)
    {
        var visited = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>(initial);
        while (pending.TryDequeue(out var key))
        {
            if (visited.Add(key))
            {
                yield return key;
                foreach (var neighbor in neighbors(key))
                {
                    pending.Enqueue(neighbor);
                }
            }
        }
    }
}
