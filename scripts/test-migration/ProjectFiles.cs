using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

// The .cs files a project compiles, read from its project file rather than from MSBuild, so the
// tool needs no restore. It follows the default glob, <Compile Include> with its Exclude, and
// <Compile Remove>. Conditions are ignored, and an item a .props or .targets file adds is not seen.
static class ProjectFiles
{
    static readonly HashSet<string> SkippedDirectories = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin",
        "obj",
        "node_modules",
    };

    public static string? FindProject(string argument)
    {
        if (
            File.Exists(argument)
            && argument.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase)
        )
        {
            return Path.GetFullPath(argument);
        }
        if (!Directory.Exists(argument))
        {
            return null;
        }
        var projects = Directory.GetFiles(argument, "*.csproj");
        return projects.Length == 1 ? Path.GetFullPath(projects[0]) : null;
    }

    public static SortedSet<string> Sources(string project, Report? report)
    {
        var directory = Path.GetDirectoryName(project)!;
        var document = XDocument.Load(project, LoadOptions.SetLineInfo);
        var files = new SortedSet<string>(StringComparer.Ordinal);

        var defaults = !document
            .Descendants()
            .Any(e =>
                e.Name.LocalName == "EnableDefaultCompileItems"
                && e.Value.Trim().Equals("false", StringComparison.OrdinalIgnoreCase)
            );
        if (defaults)
        {
            files.UnionWith(
                Walk(directory).Where(f => f.EndsWith(".cs", StringComparison.Ordinal))
            );
        }

        var items = document.Descendants().Where(e => e.Name.LocalName == "Compile").ToList();
        foreach (var item in items)
        {
            if (item.Attribute("Include") is not { } include)
            {
                continue;
            }
            var excluded = Expand(directory, item.Attribute("Exclude")?.Value, null, null)
                .ToHashSet();
            void Unresolved(string spec) =>
                report?.Add(
                    project,
                    ((IXmlLineInfo)item).LineNumber,
                    $"<Compile Include=\"{spec}\">: the tool does not expand MSBuild properties or metadata, so it did not rewrite what this names"
                );
            files.UnionWith(
                Expand(directory, include.Value, Unresolved, null).Where(f => !excluded.Contains(f))
            );
        }
        foreach (var item in items)
        {
            if (item.Attribute("Remove") is { } remove)
            {
                files.ExceptWith(Expand(directory, remove.Value, null, files));
            }
        }
        return files;
    }

    // Every project file below the repository root, or none when the project is not in a git checkout.
    public static IEnumerable<string> RepositoryProjects(string project)
    {
        var directory = Path.GetDirectoryName(project);
        while (directory is not null && !Path.Exists(Path.Combine(directory, ".git")))
        {
            directory = Path.GetDirectoryName(directory);
        }
        return directory is null
            ? []
            : Walk(directory).Where(f => f.EndsWith(".csproj", StringComparison.Ordinal));
    }

    static IEnumerable<string> Walk(string directory)
    {
        var pending = new Stack<string>([directory]);
        while (pending.Count > 0)
        {
            var current = pending.Pop();
            foreach (var file in Directory.EnumerateFiles(current))
            {
                yield return file;
            }
            foreach (var child in Directory.EnumerateDirectories(current))
            {
                var name = Path.GetFileName(child);
                if (!name.StartsWith('.') && !SkippedDirectories.Contains(name))
                {
                    pending.Push(child);
                }
            }
        }
    }

    // An MSBuild item spec: paths and globs separated by ';', relative to the project directory.
    // A Remove matches against the files already included, which is how MSBuild applies it too.
    static IEnumerable<string> Expand(
        string directory,
        string? spec,
        Action<string>? unresolved,
        IEnumerable<string>? candidates
    )
    {
        foreach (
            var raw in (spec ?? "").Split(
                ';',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            )
        )
        {
            if (raw.Contains("$(") || raw.Contains("@(") || raw.Contains("%("))
            {
                unresolved?.Invoke(raw);
                continue;
            }
            var segments = raw.Replace('\\', '/').Split('/');
            var wildcard = Array.FindIndex(segments, s => s.Contains('*') || s.Contains('?'));
            if (wildcard < 0)
            {
                var path = Path.GetFullPath(Path.Combine(directory, raw.Replace('\\', '/')));
                if (File.Exists(path))
                {
                    yield return path;
                }
                continue;
            }
            var root = Path.GetFullPath(
                Path.Combine(directory, string.Join('/', segments[..wildcard]))
            );
            if (!Directory.Exists(root))
            {
                continue;
            }
            var pattern = Glob(segments[wildcard..]);
            var files =
                candidates?.Where(f =>
                    f.StartsWith(root + Path.DirectorySeparatorChar, StringComparison.Ordinal)
                )
                ?? Walk(root);
            foreach (var file in files.ToList())
            {
                if (pattern.IsMatch(Path.GetRelativePath(root, file).Replace('\\', '/')))
                {
                    yield return file;
                }
            }
        }
    }

    static Regex Glob(string[] segments)
    {
        var pattern = new StringBuilder("^");
        for (var i = 0; i < segments.Length; i++)
        {
            var last = i == segments.Length - 1;
            if (segments[i] == "**")
            {
                pattern.Append(last ? ".*" : "(?:[^/]+/)*");
                continue;
            }
            foreach (var c in segments[i])
            {
                pattern.Append(
                    c switch
                    {
                        '*' => "[^/]*",
                        '?' => "[^/]",
                        _ => Regex.Escape(c.ToString()),
                    }
                );
            }
            if (!last)
            {
                pattern.Append('/');
            }
        }
        return new Regex(
            pattern.Append('$').ToString(),
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant
        );
    }
}
