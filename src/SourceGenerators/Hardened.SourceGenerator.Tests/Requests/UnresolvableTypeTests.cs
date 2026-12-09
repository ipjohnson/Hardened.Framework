using Hardened.SourceGeneration.Testing;
using Hardened.SourceGenerator.Requests;
using Hardened.SourceGenerator.Tests.Infrastructure;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Hardened.SourceGenerator.Tests.Requests;

/// <summary>
/// A handler signature naming a type the compiler cannot resolve.
///
/// <para>
/// This used to throw out of the syntax transform. Roslyn reports that as <c>CS8785</c> at warning
/// severity and the generator then contributes <em>nothing to the whole assembly</em> — every
/// route, every parameter bag and the dependency registration, lost over one parameter in one
/// method. A compiling project cannot reach it, but an editor does constantly: a signature is
/// briefly invalid on the way to being valid, mid-rename or before the model class is written, and
/// in that window every generated type in the project disappears.
/// </para>
///
/// <para>
/// The cause was <c>parameter.Type?.GetTypeDefinition(context)!</c> — the <c>?.</c> honest about
/// resolution returning null, the <c>!</c> suppressing the warning that said so, and a dereference
/// a few lines later. Fixed 2026-08-12: the parameter is recorded as
/// <see cref="ParameterBindType.Unresolved"/>, the handler is skipped where source is written, and
/// the reason is reported as <c>HOAG010</c>.
/// </para>
/// </summary>
public class UnresolvableTypeTests
{
    /// <summary>One handler that cannot resolve its parameter, beside two that are fine.</summary>
    private const string OneBrokenHandler = """
        [Get("/orders")]
        public string List() => "";

        [Post("/orders")]
        public string Save(NotDeclaredAnywhere model) => "";

        [Get("/orders/{id}")]
        public string Get(string id) => id;
        """;

    private static GeneratorResult Generate() =>
        RequestGeneratorHarness.Generate(RequestGeneratorHarness.Controller(OneBrokenHandler));

    [VerifyTest]
    public void TheGeneratorDoesNotThrow()
    {
        Assert.Empty(Generate().GeneratorExceptions);
    }

    /// <summary>
    /// The behaviour the whole change is for: one unbindable signature costs its own handler and
    /// nothing else.
    /// </summary>
    [VerifyTest]
    public void EveryOtherHandlerInTheAssemblyStillGenerates()
    {
        var result = Generate();

        Assert.Contains(result.GeneratedSources.Keys, key => key.Contains("List"));
        Assert.Contains(result.GeneratedSources.Keys, key => key.Contains("Get"));
    }

    [VerifyTest]
    public void TheHandlerThatCouldNotBindIsNotGenerated()
    {
        Assert.DoesNotContain(Generate().GeneratedSources.Keys, key => key.Contains("Save"));
    }

    /// <summary>
    /// The routing table has to agree. Routing to a handler class that was never emitted would
    /// produce a table referencing a type that does not exist — uncompilable output, which is
    /// worse than the missing route.
    /// </summary>
    [VerifyTest]
    public void TheRoutingTableDoesNotRouteToTheHandlerThatWasSkipped()
    {
        // A routing table is only emitted for an application, so this case supplies its own
        // rather than going through the single-controller helper.
        var result = RequestGeneratorHarness.Generate(
            """
            using Hardened.Shared.Runtime.Attributes;
            using Hardened.Web.Runtime.Attributes;

            namespace TestApp;

            [HardenedModule]
            public partial class TestApplication { }

            public class TestController {
                [Get("/orders")]
                public string List() => "";

                [Post("/orders")]
                public string Save(NotDeclaredAnywhere model) => "";
            }
            """
        );

        var routing = result
            .GeneratedSources.Where(pair => pair.Value.Contains("class RoutingTable"))
            .Select(pair => pair.Value)
            .FirstOrDefault();

        Assert.True(
            routing != null,
            "No routing table was generated. Files: "
                + string.Join(", ", result.GeneratedSources.Keys)
        );

        Assert.DoesNotContain("Save", routing!);

        // The one that did bind is still routed.
        Assert.Contains("List", routing!);
    }

    [VerifyTest]
    public void TheReasonIsReported()
    {
        var diagnostic = Assert.Single(
            Generate().GeneratorDiagnostics,
            candidate => candidate.Id == UnresolvedHandler.DiagnosticId
        );

        var message = diagnostic.GetMessage();

        Assert.Contains("Save", message);
        Assert.Contains("model", message);
    }

    /// <summary>
    /// A warning, not an error. The compiler already reports <c>CS0246</c> for the name itself, so
    /// this says only the part it cannot: that the handler was dropped as a result.
    /// </summary>
    [VerifyTest]
    public void TheReasonIsAWarningRatherThanAnError()
    {
        var diagnostic = Assert.Single(
            Generate().GeneratorDiagnostics,
            candidate => candidate.Id == UnresolvedHandler.DiagnosticId
        );

        Assert.Equal(DiagnosticSeverity.Warning, diagnostic.Severity);
    }

    /// <summary>
    /// A skipped handler whose other parameters carry constraints. Its validator named the handler's
    /// <c>Parameters</c> class, which was never written, so the build failed on a <c>CS0234</c> in
    /// <c>obj/</c> where the warning says only the handler is lost.
    /// </summary>
    [VerifyTest]
    public void ASkippedHandlerGetsNoValidator(CancellationToken cancellationToken)
    {
        var result = GenerateValidated(
            "public string Get([Range(Min = 1)] int id, NotDeclaredAnywhere other) => \"\";"
        );

        Assert.DoesNotContain(
            result.GeneratedSources.Keys,
            key => key.Contains("ParametersValidator")
        );
        Assert.DoesNotContain(
            result.Compilation.GetDiagnostics(cancellationToken),
            diagnostic => diagnostic.Id == "CS0234"
        );
    }

    /// <summary>The same handler with every parameter resolved gets its validator.</summary>
    [VerifyTest]
    public void AGeneratedHandlerGetsItsValidator()
    {
        var result = GenerateValidated("public string Get([Range(Min = 1)] int id) => \"\";")
            .AssertNoErrors();

        Assert.Contains(result.GeneratedSources.Keys, key => key.Contains("ParametersValidator"));
    }

    /// <summary>
    /// One constrained handler, with the build property ValidationModules' package sets, so the
    /// parameters validator is emitted.
    /// </summary>
    private static GeneratorResult GenerateValidated(string handler) =>
        RequestGeneratorHarness.Generate(
            new Dictionary<string, string>
            {
                ["Test.cs"] = $$"""
                using Hardened.Web.Runtime.Attributes;
                using ValidationModules.Constraints;

                namespace TestApp;

                public class TestController {
                    [Get("/orders/{id}")]
                    {{handler}}
                }
                """,
            },
            new Dictionary<string, string> { ["ValidationModules_Registration"] = "" }
        );

    /// <summary>
    /// It is reported once, not once per handler in the assembly - the per-handler output stage
    /// reports it, and the routing table skips silently.
    /// </summary>
    [VerifyTest]
    public void TheReasonIsReportedOncePerBrokenHandler()
    {
        var reported = Generate()
            .GeneratorDiagnostics.Count(candidate =>
                candidate.Id == UnresolvedHandler.DiagnosticId
            );

        Assert.Equal(1, reported);
    }

    /// <summary>
    /// The same parameter with a binding attribute on it. The 2026-08-12 fix changed the
    /// unattributed path and left every attributed one carrying the null behind a <c>!</c>, so
    /// naming where a parameter comes from brought the crash back: one attribute, one unresolved
    /// type, and the whole assembly lost its generated code again.
    /// </summary>
    /// <remarks>
    /// Reported in the 0.36 trial as a parameter typed after the generated <c>Links</c> class,
    /// which is one way to have a type the compilation does not declare. The attribute is what
    /// decides it, not the type: the trial's own reading, that the type alone did it, is what the
    /// unattributed cases above disprove.
    /// </remarks>
    [VerifyTest]
    [Row("[FromServices]")]
    [Row("[FromBody]")]
    [Row("[FromHeader(\"x-tenant\")]")]
    [Row("[FromQueryString(\"tenant\")]")]
    [Row("[FromCookie(\"tenant\")]")]
    [Row("[FromForm(\"tenant\")]")]
    public void ABindingAttributeDoesNotMakeAnUnresolvableTypeBind(string attribute)
    {
        var result = RequestGeneratorHarness.Generate(
            RequestGeneratorHarness.Controller(
                $$"""
                    [Get("/orders")]
                    public string List() => "";

                    [Post("/orders")]
                    public string Save({{attribute}} NotDeclaredAnywhere model) => "";
                """
            )
        );

        Assert.Empty(result.GeneratorExceptions);
        Assert.Contains(result.GeneratedSources.Keys, key => key.Contains("List"));
        Assert.DoesNotContain(result.GeneratedSources.Keys, key => key.Contains("Save"));

        var diagnostic = Assert.Single(
            result.GeneratorDiagnostics,
            candidate => candidate.Id == UnresolvedHandler.DiagnosticId
        );

        Assert.Contains("model", diagnostic.GetMessage());
    }

    /// <summary>
    /// An attribute the generator has no case for reaches the same null through
    /// <c>DefaultGetParameterFromAttribute</c>, which had the same defect. Declared here rather
    /// than in the theory above because the attribute class has to be a sibling of the controller.
    /// </summary>
    [VerifyTest]
    public void AnAttributeTheGeneratorDoesNotKnowDoesNotMakeItBindEither()
    {
        var result = RequestGeneratorHarness.Generate(
            """
            using System;
            using Hardened.Web.Runtime.Attributes;

            namespace TestApp;

            public class TagAttribute : Attribute { }

            public class TestController {
                [Get("/orders")]
                public string List() => "";

                [Post("/orders")]
                public string Save([Tag] NotDeclaredAnywhere model) => "";
            }
            """
        );

        Assert.Empty(result.GeneratorExceptions);
        Assert.Contains(result.GeneratedSources.Keys, key => key.Contains("List"));
        Assert.DoesNotContain(result.GeneratedSources.Keys, key => key.Contains("Save"));
    }
}
