using Hardened.Library.SourceGenerator;
using Hardened.Shared.Runtime.Attributes;
using Hardened.Shared.Runtime.Configuration;
using Hardened.SourceGeneration.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hardened.Shared.Runtime.Tests.Generator;

/// <summary>
/// <see cref="LibrarySourceGenerator"/> run twice over one driver, asserting why the second run
/// did or did not recompute each output.
/// </summary>
/// <remarks>
/// The generator runs alone, without the DependencyModules generator a consumer installs beside it,
/// so a recomputed output is this generator's. The source carries a configuration model as well as
/// the module, so the module file, the configuration entry point and the model's implementation are
/// all among the outputs checked.
/// </remarks>
public class LibraryGeneratorCachingTests
{
    private static readonly Type[] Anchors =
    [
        typeof(HardenedModuleAttribute), // Hardened.Shared.Runtime
        typeof(IConfigurationPackage), // Hardened.Shared.Runtime
        typeof(IServiceCollection), // Microsoft.Extensions.DependencyInjection.Abstractions
    ];

    private static string Source(
        string configurationFields = "private string _serviceUrl = \"\";",
        string helperBody = "return 1;",
        string trailing = ""
    ) =>
        $$"""
            using Hardened.Shared.Runtime.Attributes;

            namespace TestApp;

            [HardenedModule]
            public partial class TestModule { }

            [ConfigurationModel]
            public partial class ServiceOptions {
                {{configurationFields}}
            }

            public class Helper {
                public int Compute() { {{helperBody}} }
            }
            {{trailing}}
            """;

    private static IncrementalRunResult Rerun(string first, string second) =>
        GeneratorTestHarness.RunIncremental(
            new Dictionary<string, string> { ["Test.cs"] = first },
            new Dictionary<string, string> { ["Test.cs"] = second },
            [new LibrarySourceGenerator()],
            Anchors
        );

    [VerifyTest]
    [Row("a comment", "\n// an explanatory comment\n")]
    [Row("whitespace", "\n\n\n")]
    public void AnEditThatChangesNoOutputLeavesEveryOutputCached(string edit, string trailing)
    {
        var result = Rerun(Source(), Source(trailing: trailing));

        Assert.NotEmpty(result.FirstRun);
        Assert.True(
            result.AllOutputsCached,
            $"{edit} recomputed: " + string.Join(", ", result.OutputReasons)
        );
        Assert.Equal(result.FirstRun, result.SecondRun);
    }

    /// <summary>
    /// A method body the generator does not read. Editing a body is most of what happens between
    /// two runs in an editor.
    /// </summary>
    [VerifyTest]
    public void EditingAMethodBodyLeavesEveryOutputCached()
    {
        var result = Rerun(Source(), Source(helperBody: "var x = 2; return x;"));

        Assert.True(
            result.AllOutputsCached,
            "Recomputed: " + string.Join(", ", result.OutputReasons)
        );
        Assert.Equal(result.FirstRun, result.SecondRun);
    }

    /// <summary>
    /// A field added to the configuration model changes its generated interface and
    /// implementation, so serving the cached output would leave them describing the old model.
    /// </summary>
    [VerifyTest]
    public void AddingAConfigurationFieldRecomputesTheOutput()
    {
        var result = Rerun(
            Source(),
            Source(
                configurationFields: """
                private string _serviceUrl = "";
                private int _retentionDays = 180;
                """
            )
        );

        Assert.False(result.AllOutputsCached);
        Assert.NotEqual(result.FirstRun, result.SecondRun);
    }
}
