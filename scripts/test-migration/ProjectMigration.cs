using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

static class ProjectMigration
{
    const string SchedulingFile = "TestScheduling.cs";

    // What marks a file as written for VerificationGlue, so that a second run sees the same files a
    // first run rewrote.
    static readonly Regex VerificationGlueSource = new(
        @"\[(VerifyTest|Row|RowSource|ScheduleGroup)\b|\bIAsyncInitializer\b|\bVerificationGlue\.",
        RegexOptions.Compiled
    );

    public static void Run(string project, Report report)
    {
        var projectFile = SourceFile.Read(project);
        var name = Path.GetFileNameWithoutExtension(project);
        if (!name.EndsWith(".Tests", StringComparison.Ordinal))
        {
            report.Add(
                project,
                1,
                "the VerificationGlue ItemGroup in src/Directory.Build.props applies only to a project named .Tests; the tool left the project alone"
            );
            return;
        }
        var runner = Regex.Match(
            projectFile.Text,
            @"<HardenedTestRunner>\s*(\w+)\s*</HardenedTestRunner>"
        );
        if (runner.Success && runner.Groups[1].Value != "VerificationGlue")
        {
            report.Add(
                project,
                LineOf(projectFile.Text, runner.Index),
                $"the project runs on {runner.Groups[1].Value}, not xUnit; the tool left it alone"
            );
            return;
        }

        // First, so the line a report gives for a <Compile> item is its line in the edited file.
        MigrateProjectFile(projectFile, report);

        var parseOptions = new CSharpParseOptions(LanguageVersion.Preview);
        var sources = new List<(SourceFile File, SyntaxTree Tree)>();
        foreach (var path in ProjectFiles.Sources(project, report))
        {
            var file = SourceFile.Read(path);
            var tree = CSharpSyntaxTree.ParseText(file.Text, parseOptions, path);
            var error = tree.GetDiagnostics()
                .FirstOrDefault(d => d.Severity == DiagnosticSeverity.Error);
            if (error is not null)
            {
                report.Add(
                    path,
                    error.Location.GetLineSpan().StartLinePosition.Line + 1,
                    $"{error.Id}: Roslyn {typeof(CSharpSyntaxTree).Assembly.GetName().Version} does not parse the file, so the tool left it alone"
                );
                continue;
            }
            sources.Add((file, tree));
        }

        var index = new ProjectIndex(sources.Select(s => s.Tree));
        var migrated = new List<string>();
        foreach (var (file, tree) in sources)
        {
            var rewriter = new TestRewriter(index);
            var text = rewriter.Visit(tree.GetRoot())!.ToFullString();
            if (rewriter.HasMockParameter)
            {
                text = Mocks.MoveToVerificationGlueMocks(text, file, report);
            }
            var line = LineMap.Between(file.Text, text);
            foreach (var finding in rewriter.Findings)
            {
                report.Add(file.Path, line(finding.Line), finding.Message);
            }
            file.Write(text);
            if (VerificationGlueSource.IsMatch(text))
            {
                migrated.Add(file.Path);
            }
        }

        WriteScheduling(project, sources.Select(s => s.File), report);
        ReportSharedFiles(project, migrated, report);
    }

    static void MigrateProjectFile(SourceFile project, Report report)
    {
        var text = project.Text;
        var newLine = project.NewLine;
        // The local-checkout pair: an optional comment, a ProjectReference and a PackageReference.
        foreach (
            var package in new[] { "DependencyModules.xUnit4", "DependencyModules.NSubstitute" }
        )
        {
            var escaped = Regex.Escape(package);
            text = Regex.Replace(
                text,
                @"[ \t]*<!--[^>]*-->\r?\n(?=\s*<(Project|Package)Reference Include=""[^""]*"
                    + escaped
                    + "[.\"])",
                ""
            );
            text = Regex.Replace(
                text,
                @"[ \t]*<ProjectReference Include=""[^""]*"
                    + escaped
                    + @"\.csproj""[^>]*/>[ \t]*\r?\n",
                ""
            );
            text = Regex.Replace(
                text,
                @"[ \t]*<PackageReference Include=""" + escaped + @"""[^>]*/>[ \t]*\r?\n",
                ""
            );
        }
        text = Regex.Replace(text, @"\r?\n[ \t]*<ItemGroup>\s*</ItemGroup>[ \t]*\r?\n", newLine);
        if (!text.Contains("<HardenedTestRunner>", StringComparison.Ordinal))
        {
            text = Regex.Replace(
                text,
                @"([ \t]*)<TargetFramework>.*?</TargetFramework>[ \t]*\r?\n",
                m =>
                    $"{m.Value}{m.Groups[1].Value}<HardenedTestRunner>VerificationGlue</HardenedTestRunner>{newLine}",
                RegexOptions.None,
                TimeSpan.FromSeconds(1)
            );
        }
        if (!text.Contains("<HardenedTestRunner>", StringComparison.Ordinal))
        {
            report.Add(
                project.Path,
                1,
                "no <TargetFramework> line to put <HardenedTestRunner>VerificationGlue</HardenedTestRunner> beside; add it by hand"
            );
        }
        foreach (
            Match match in Regex.Matches(
                text,
                @"<(?:Package|Project)Reference Include=""[^""]*?(xunit[^""\\/]*?|SimpleFixture\.xUnit)(?:\.csproj)?""",
                RegexOptions.IgnoreCase
            )
        )
        {
            report.Add(
                project.Path,
                LineOf(text, match.Index),
                $"{match.Groups[1].Value}: an xUnit package the project still references"
            );
        }
        foreach (
            Match match in Regex.Matches(
                text,
                @"<ProjectReference Include=""([^""$]*\.(?:Tests|NUnitTests)\.csproj)"""
            )
        )
        {
            var referenced = Path.GetFullPath(
                Path.Combine(
                    Path.GetDirectoryName(project.Path)!,
                    match.Groups[1].Value.Replace('\\', '/')
                )
            );
            if (
                File.Exists(referenced)
                && !Regex.IsMatch(
                    File.ReadAllText(referenced),
                    @"<HardenedTestRunner>\s*VerificationGlue\s*<"
                )
            )
            {
                report.Add(
                    project.Path,
                    LineOf(text, match.Index),
                    $"{Path.GetFileName(referenced)}: a test project still on xUnit, whose xunit.v3 reaches this one; move what this project uses out of it, or migrate it first"
                );
            }
        }
        project.Write(text);
    }

    // xUnit runs the tests of one class one at a time and different classes in parallel.
    // VerificationGlue runs every test in parallel unless the assembly says otherwise.
    static void WriteScheduling(string project, IEnumerable<SourceFile> sources, Report report)
    {
        if (sources.Any(s => s.Text.Contains("RunClassTestsOneAtATime", StringComparison.Ordinal)))
        {
            return;
        }
        var path = Path.Combine(Path.GetDirectoryName(project)!, SchedulingFile);
        if (File.Exists(path))
        {
            report.Add(
                path,
                1,
                "the file exists and does not hold [assembly: RunClassTestsOneAtATime]"
            );
            return;
        }
        File.WriteAllText(
            path,
            "// xUnit's default: the tests of one class run one at a time, and classes run in parallel.\n"
                + "[assembly: RunClassTestsOneAtATime]\n"
        );
    }

    // A file this project now compiles for VerificationGlue that another project still compiles for
    // xUnit breaks that project's build. Both have to move in the same change.
    static void ReportSharedFiles(string project, List<string> migrated, Report report)
    {
        if (migrated.Count == 0)
        {
            return;
        }
        foreach (var other in ProjectFiles.RepositoryProjects(project))
        {
            if (string.Equals(other, project, StringComparison.Ordinal))
            {
                continue;
            }
            var text = File.ReadAllText(other);
            if (Regex.IsMatch(text, @"<HardenedTestRunner>\s*VerificationGlue\s*<"))
            {
                continue;
            }
            var shared = ProjectFiles.Sources(other, null);
            foreach (var file in migrated.Where(shared.Contains))
            {
                report.Add(
                    file,
                    1,
                    $"{Path.GetRelativePath(Environment.CurrentDirectory, other)} compiles this file too and is still on xUnit; migrate it in the same change"
                );
            }
        }
    }

    public static int LineOf(string text, int index) => text.AsSpan(0, index).Count('\n') + 1;
}
