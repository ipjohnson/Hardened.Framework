using Hardened.SourceGeneration.Testing;
using Xunit;

namespace Hardened.OpenApi.SourceGenerator.Tests;

/// <summary>
/// <see cref="SpecSourceGenerator"/> run twice over one driver, asserting why the second run did or
/// did not recompute each output.
/// </summary>
/// <remarks>
/// The specification is fixed and the C# is edited, because the C# is what changes on every
/// keystroke. The generator reads a model rather than the yaml, so the outputs checked include a
/// handler per operation and the routing table.
/// </remarks>
public class SpecGeneratorCachingTests
{
    private static string Source(
        string methodAttributes = "",
        string body = "Task.FromResult(new Pet(\"1\"))",
        string trailing = ""
    ) =>
        $$"""
            using System;
            using System.Threading.Tasks;
            using Hardened.Requests.Abstract.Attributes;
            using Hardened.Shared.Runtime.Attributes;
            using TestNamespace.Models;
            using TestNamespace.Services;

            namespace TestNamespace;

            [HardenedModule]
            public partial class TestApp { }

            [AttributeUsage(AttributeTargets.All)]
            public class AuditAttribute : Attribute { }

            [Handler]
            public class PetServiceImpl : IPetService {
                {{methodAttributes}}
                public Task<Pet> ListPets() => {{body}};
            }
            {{trailing}}
            """;

    private static IncrementalRunResult Rerun(string first, string second) =>
        OpenApiGenerator.RunIncremental(Specs.Minimal, first, second);

    [VerifyTest]
    [Row("a comment", "\n// an explanatory comment\n")]
    [Row("whitespace", "\n\n\n")]
    public void AnEditThatChangesNoOutputLeavesEveryOutputCached(string edit, string trailing)
    {
        var result = Rerun(Source(), Source(trailing: trailing));

        Assert.Contains(result.FirstRun.Keys, name => name.StartsWith("PetController_ListPets"));
        Assert.True(
            result.AllOutputsCached,
            $"{edit} recomputed: " + string.Join(", ", result.OutputReasons)
        );
        Assert.Equal(result.FirstRun, result.SecondRun);
    }

    /// <summary>
    /// The handler's body. The generator reads which interface a handler implements and the
    /// filters it carries, not what its methods do.
    /// </summary>
    [VerifyTest]
    public void EditingAHandlerBodyLeavesEveryOutputCached()
    {
        var result = Rerun(Source(), Source(body: "Task.FromResult(new Pet(\"2\"))"));

        Assert.True(
            result.AllOutputsCached,
            "Recomputed: " + string.Join(", ", result.OutputReasons)
        );
        Assert.Equal(result.FirstRun, result.SecondRun);
    }

    /// <summary>
    /// A filter added to a handler method reaches the generated handler, so serving the cached
    /// handler would leave the filter out of the pipeline.
    /// </summary>
    [VerifyTest]
    public void AddingAFilterToAHandlerRecomputesTheOutput()
    {
        var result = Rerun(Source(), Source(methodAttributes: "[Audit]"));

        Assert.False(result.AllOutputsCached);
        Assert.NotEqual(result.FirstRun, result.SecondRun);
    }
}
