extern alias functiongenerator;
using functiongenerator::Hardened.Function.SourceGenerator;
using Hardened.SourceGeneration.Testing;
using Hardened.SourceGenerator.Tests.Infrastructure;
using Xunit;

namespace Hardened.SourceGenerator.Tests.Function;

/// <summary>
/// The shipped <see cref="FunctionLibrarySourceGenerator"/> run twice over one driver, asserting
/// why the second run did or did not recompute each output.
/// </summary>
/// <remarks>
/// <see cref="IncrementalFunctionGenerationTests"/> drives the same pipeline through
/// <see cref="FunctionGenerator"/>, which rebuilds the shipped generator's entry-point provider by
/// hand. These run the shipped type, so a provider or comparer that drifts in the wrapper fails here.
/// </remarks>
public class FunctionLibraryGeneratorCachingTests
{
    private static string Application(
        string signature = "public string Process(DataModel model) { return model.Value; }",
        string trailing = ""
    ) =>
        $$"""
            using System.Threading.Tasks;
            using Hardened.Requests.Abstract.Attributes;
            using Hardened.Shared.Runtime.Attributes;

            namespace TestApp;

            public class DataModel { public string Value { get; set; } = ""; }

            [HardenedModule]
            public partial class TestApplication { }

            public class TestFunctions {
                [HardenedFunction]
                {{signature}}
            }
            {{trailing}}
            """;

    private static IncrementalRunResult Rerun(string first, string second) =>
        GeneratorTestHarness.RunIncremental(
            new Dictionary<string, string> { ["Test.cs"] = first },
            new Dictionary<string, string> { ["Test.cs"] = second },
            [new FunctionLibrarySourceGenerator()],
            FunctionGeneratorHarness.Anchors
        );

    [VerifyTest]
    [Row("a comment", "\n// an explanatory comment\n")]
    [Row("whitespace", "\n\n\n")]
    public void AnEditThatChangesNoOutputLeavesEveryOutputCached(string edit, string trailing)
    {
        var result = Rerun(Application(), Application(trailing: trailing));

        Assert.Contains("TestApplication.FunctionHandlers.cs", result.FirstRun.Keys);
        Assert.True(
            result.AllOutputsCached,
            $"{edit} recomputed: " + string.Join(", ", result.OutputReasons)
        );
        Assert.Equal(result.FirstRun, result.SecondRun);
    }

    /// <summary>
    /// The handler's own body. Only its signature reaches the model.
    /// </summary>
    [VerifyTest]
    public void EditingAHandlerBodyLeavesEveryOutputCached()
    {
        var result = Rerun(
            Application(),
            Application(
                signature: "public string Process(DataModel model) { var value = model.Value; return value; }"
            )
        );

        Assert.True(
            result.AllOutputsCached,
            "Recomputed: " + string.Join(", ", result.OutputReasons)
        );
        Assert.Equal(result.FirstRun, result.SecondRun);
    }

    /// <summary>
    /// A handler made async awaits its result, so serving the cached handler would leave one that
    /// never awaits.
    /// </summary>
    [VerifyTest]
    public void MakingAHandlerAsyncRecomputesTheOutput()
    {
        var result = Rerun(
            Application(),
            Application(
                signature: "public Task<string> Process(DataModel model) => Task.FromResult(model.Value);"
            )
        );

        Assert.False(result.AllOutputsCached);
        Assert.NotEqual(result.FirstRun, result.SecondRun);
    }
}
