// Moves an xUnit test project to VerificationGlue.Tests, and prints what it leaves for a person
// as file:line lines. Exits 0 when nothing is left, 1 when something is, and 2 on a bad argument.

if (args.Length == 0)
{
    Console.Error.WriteLine(
        "usage: dotnet run --project scripts/test-migration -- <test project directory or .csproj>..."
    );
    return 2;
}

var report = new Report();
foreach (var argument in args)
{
    var project = ProjectFiles.FindProject(argument);
    if (project is null)
    {
        Console.Error.WriteLine($"{argument}: not a .csproj, or a directory holding exactly one");
        return 2;
    }
    ProjectMigration.Run(project, report);
}

foreach (var line in report.Lines)
{
    Console.WriteLine(line);
}
Console.Error.WriteLine($"{report.Count} construct(s) left for a person");
return report.Count == 0 ? 0 : 1;
