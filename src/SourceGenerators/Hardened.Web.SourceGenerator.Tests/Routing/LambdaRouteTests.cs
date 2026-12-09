using Hardened.Requests.Abstract.Attributes;
using Hardened.SourceGeneration.Testing;
using Hardened.Web.Runtime.Attributes;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Hardened.Web.SourceGenerator.Tests.Routing;

/// <summary>
/// A route registered with a lambda, read from its call site.
/// </summary>
/// <remarks>
/// <para>
/// The generator reads everything a handler is made of except the path - the verb, the parameters,
/// the return type - emits the handler, and rewrites the call to one that carries it. The declared
/// method throws, so a call site the build did not see is loud rather than subtly different.
/// </para>
/// <para>
/// The parameters are classified by type, because there is no template to classify them against.
/// An attribute route keeps the rule it has.
/// </para>
/// </remarks>
public class LambdaRouteTests
{
    private static readonly Type[] Anchors = [typeof(GetAttribute), typeof(FromBodyAttribute)];

    private static string Application(string body, string classAttribute) =>
        $$"""
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Hardened.Requests.Abstract.Attributes;
            using Hardened.Shared.Runtime.Attributes;
            using Hardened.Web.Runtime.Attributes;
            using Hardened.Web.Runtime.Routing;

            namespace TestApp;

            [HardenedModule]
            public partial class TestApplication { }

            public interface IClock { }

            public record Order(int Id);

            /// <summary>An output, in the one sense the generator cares about.</summary>
            public class Card : Hardened.Requests.Abstract.Outputs.IHardenedResponseOutput<Order> {
                public Task WriteOutput(Hardened.Requests.Abstract.Execution.IExecutionContext context) => Task.CompletedTask;
            }

            {{classAttribute}}
            public class Routes : IRouteRegistration {
                public ValueTask Register(IRouteRegistry routes, CancellationToken cancellationToken) {
                    {{body}}

                    return default;
                }
            }
            """;

    private static GeneratorResult Generate(string body, string classAttribute = "") =>
        GeneratorTestHarness.Run(
            new Dictionary<string, string> { ["Test.cs"] = Application(body, classAttribute) },
            new IIncrementalGenerator[] { new WebLibrarySourceGenerator() },
            Anchors
        );

    private static string Emitted(string body, string classAttribute = "") =>
        Generate(body, classAttribute).AssertNoErrors().SourceContaining("RegisteredLambdas");

    [VerifyTest]
    public void ALambdaRegistrationEmitsAHandlerAndAnInterceptor()
    {
        var emitted = Emitted("""routes.Get("/orders/{id:int}", (int id) => id.ToString());""");

        Assert.Contains("InterceptsLocation", emitted);
        Assert.Contains(
            "IRouteRegistry routes, string path, global::System.Delegate handler",
            emitted
        );
        Assert.Contains("RegisteredRouteHandler(", emitted);
    }

    /// <remarks>
    /// Declared here because net8.0 does not have it, and <c>file</c>-scoped so an application on a
    /// framework that does, or running a second generator that emits its own, has one per file
    /// rather than a collision.
    /// </remarks>
    [VerifyTest]
    public void TheAttributeTheCompilerReadsIsDeclared()
    {
        var emitted = Emitted("""routes.Get("/orders/{id:int}", (int id) => id.ToString());""");

        Assert.Contains("file sealed class InterceptsLocationAttribute", emitted);
    }

    /// <remarks>
    /// The lambda's natural type, written out. A <c>Delegate</c> field would mean
    /// <c>DynamicInvoke</c>, which allocates an argument array per request and does not trim.
    /// </remarks>
    [VerifyTest]
    public void TheDelegateIsCastToItsNaturalType()
    {
        var emitted = Emitted("""routes.Get("/orders/{id:int}", (int id) => id.ToString());""");

        Assert.Contains("Func<int, string>)handler", emitted);
    }

    [VerifyTest]
    [Row("Get", "GET")]
    [Row("Post", "POST")]
    [Row("Put", "PUT")]
    [Row("Patch", "PATCH")]
    [Row("Delete", "DELETE")]
    public void EveryVerbIsRead(string method, string verb)
    {
        var emitted = Emitted($$"""routes.{{method}}("/orders", () => "ok");""");

        Assert.Contains("\"" + verb + "\"", emitted);
    }

    [VerifyTest]
    public void MapReadsItsVerbFromTheCall()
    {
        var emitted = Emitted("""routes.Map("head", "/orders", () => "ok");""");

        Assert.Contains("\"HEAD\"", emitted);
    }

    /// <remarks>
    /// A type that can be read from a string is a path token, matched by name when the route
    /// registers. The names travel with the handler, because a template that does not declare one
    /// binds nothing - and so does the constraint each one needs, because a template that declares
    /// the token and not the constraint lets a value the binder refuses through to it.
    /// </remarks>
    [VerifyTest]
    public void AStringConvertibleParameterIsAPathToken()
    {
        var emitted = Emitted(
            """routes.Get("/orders/{id:int}", (int id, Guid trace) => id.ToString());"""
        );

        Assert.Contains("new string[] { \"id:int|range\", \"trace:guid\" }", emitted);
    }

    /// <summary>
    /// A string token needs no constraint, because a string binds as itself and the converter
    /// cannot refuse it.
    /// </summary>
    [VerifyTest]
    public void AStringPathTokenIsNotHeldToAConstraint()
    {
        var emitted = Emitted("""routes.Get("/tags/{slug}", (string slug) => slug);""");

        Assert.Contains("new string[] { \"slug\" }", emitted);
    }

    [VerifyTest]
    public void AnInterfaceParameterComesFromTheContainer()
    {
        var emitted = Emitted("""routes.Get("/orders", (IClock clock) => "ok");""");

        Assert.Contains("global::System.Array.Empty<string>()", emitted);
        Assert.Contains("RequestServices", emitted);
    }

    [VerifyTest]
    public void ANonConvertibleParameterIsTheBody()
    {
        var emitted = Emitted("""routes.Post("/orders", (Order body) => body.Id);""");

        Assert.Contains("global::System.Array.Empty<string>()", emitted);
        Assert.DoesNotContain("new string[] { \"body\" }", emitted);
    }

    [VerifyTest]
    public void AnApplicationThatRegistersNoLambdaEmitsNothing()
    {
        var result = Generate("").AssertNoErrors();

        Assert.DoesNotContain(
            result.GeneratedSources.Keys,
            key => key.Contains("RegisteredLambdas", StringComparison.Ordinal)
        );
    }

    // ---- what the build cannot read -----------------------------------------

    private static Diagnostic? Unreadable(string body) =>
        Generate(body)
            .GeneratorDiagnostics.FirstOrDefault(diagnostic =>
                diagnostic.Id
                == Hardened.SourceGenerator.Web.Lambda.LambdaRouteDiagnostics.DiagnosticId
            );

    /// <remarks>
    /// The declared method throws at startup either way. The point of the diagnostic is that the
    /// thing to change is at the call site, which the build can point at and the exception cannot.
    /// </remarks>
    [VerifyTest]
    public void ADelegateHeldInAVariableIsReported()
    {
        var reported = Unreadable(
            """
            Func<int, string> handler = id => id.ToString();

                    routes.Get("/orders/{id:int}", handler);
            """
        );

        Assert.NotNull(reported);
        Assert.Contains("has to be a lambda written here", reported!.GetMessage());
    }

    [VerifyTest]
    public void AVerbFromAVariableIsReported()
    {
        var reported = Unreadable(
            """
            var verb = "GET";

                    routes.Map(verb, "/orders", () => "ok");
            """
        );

        Assert.NotNull(reported);
        Assert.Contains("the verb has to be a constant", reported!.GetMessage());
    }

    [VerifyTest]
    public void AControllerRegistrationIsNotReported()
    {
        Assert.Null(
            Unreadable("""routes.Get("/orders", typeof(Routes), nameof(Routes.Register));""")
        );
    }

    [VerifyTest]
    public void ALambdaWrittenAtTheCallSiteIsNotReported()
    {
        Assert.Null(Unreadable("""routes.Get("/orders/{id:int}", (int id) => id.ToString());"""));
    }

    /// <summary>
    /// What the lambda answers with, in the operation the registry splices. The return type
    /// reached neither the 200 nor <c>components/schemas</c>, so every registered operation
    /// published a bare <c>"200": {"description": "OK"}</c>.
    /// </summary>
    [VerifyTest]
    public void TheOperationCarriesWhatTheLambdaReturns()
    {
        var emitted = Emitted("""routes.Get("/orders/{id:int}", (int id) => new Order(id));""");

        Assert.Contains(
            """\"200\":{\"description\":\"OK\",\"content\":{\"application/json\":{\"schema\":{\"$ref\":\"#/components/schemas/Order\"}""",
            emitted
        );
    }

    /// <summary>
    /// And what it reads. A lambda taking a model published no <c>requestBody</c> at all, so a
    /// generated client had no parameter to send one with.
    /// </summary>
    [VerifyTest]
    public void TheOperationCarriesTheBodyTheLambdaReads()
    {
        var emitted = Emitted("""routes.Post("/orders", (Order body) => body.Id);""");

        Assert.Contains(
            """\"requestBody\":{\"required\":true,\"content\":{\"application/json\":{\"schema\":{\"$ref\":\"#/components/schemas/Order\"}""",
            emitted
        );
    }

    /// <summary>
    /// The same, through <c>Task&lt;T&gt;</c>, which is how a registered route is usually written.
    /// </summary>
    [VerifyTest]
    public void AnAsyncLambdaPublishesTheTypeInsideTheTask()
    {
        var emitted = Emitted(
            """routes.Get("/orders/{id:int}", async (int id) => await Task.FromResult(new Order(id)));"""
        );

        Assert.Contains("""#/components/schemas/Order""", emitted);
        Assert.DoesNotContain("""schemas/Task""", emitted);
    }

    /// <summary>
    /// The build writes no <c>operationId</c> for a registered route.
    /// </summary>
    /// <remarks>
    /// One registration serves every path it is registered at, so a build-time id would be one id
    /// on several operations. The registry writes it from the verb and the path instead. Before
    /// that the id came from the handler's controller type and method, which for a lambda are its
    /// delegate type and <c>Invoke</c> - so every registered operation in the application
    /// published <c>funcInvoke</c>.
    /// </remarks>
    [VerifyTest]
    public void TheOperationLeavesItsIdToTheRegistry()
    {
        var emitted = Emitted("""routes.Get("/orders/{id:int}", (int id) => new Order(id));""");

        Assert.DoesNotContain("operationId", emitted);
        Assert.DoesNotContain("funcInvoke", emitted);
    }

    /// <summary>
    /// The group a registered operation documents under is the class the registration is written
    /// in. The tag came from the handler's controller type, and a lambda's is its delegate type,
    /// so every one of them documented under <c>Func</c>.
    /// </summary>
    [VerifyTest]
    public void TheOperationDocumentsUnderTheRegisteringClass()
    {
        var emitted = Emitted("""routes.Get("/orders/{id:int}", (int id) => new Order(id));""");

        Assert.Contains("""\"tags\":[\"Routes\"]""", emitted);
        Assert.DoesNotContain("""\"Func\",""", emitted);
    }

    // ---- what the lambda declares about its response ------------------------

    /// <summary>
    /// The media types the lambda declares, in the array negotiation reads. The attribute was
    /// emitted into the handler's own metadata and read from nowhere, so it changed neither what
    /// the handler answered with nor what the cache keyed on.
    /// </summary>
    [VerifyTest]
    public void TheMediaTypesTheLambdaDeclaresReachTheHandler()
    {
        var emitted = Emitted(
            """
            routes.Get("/orders/{id:int}", [Produces("application/json", "application/x-msgpack")] (int id) => new Order(id));
            """
        );

        Assert.Contains(
            """producedContentTypes: new string[] { "application/json", "application/x-msgpack" }""",
            emitted
        );
    }

    [VerifyTest]
    public void TheOperationPublishesTheMediaTypesTheLambdaDeclares()
    {
        var emitted = Emitted(
            """
            routes.Get("/orders/{id:int}", [Produces("application/json", "application/x-msgpack")] (int id) => new Order(id));
            """
        );

        Assert.Contains(
            """\"application/x-msgpack\":{\"schema\":{\"$ref\":\"#/components/schemas/Order\"}""",
            emitted
        );
    }

    /// <remarks>
    /// The second rung a controller's declaration is read off. The class the registration is
    /// written in groups its lambdas the way a controller groups its methods.
    /// </remarks>
    [VerifyTest]
    public void AMediaTypeOnTheRegisteringClassReachesItsLambdas()
    {
        var emitted = Emitted(
            """routes.Get("/orders/{id:int}", (int id) => new Order(id));""",
            classAttribute: """[Produces("application/x-msgpack")]"""
        );

        Assert.Contains(
            """producedContentTypes: new string[] { "application/x-msgpack" }""",
            emitted
        );
    }

    [VerifyTest]
    public void ALambdaThatDeclaresNothingIsLeftNegotiating()
    {
        var emitted = Emitted("""routes.Get("/orders/{id:int}", (int id) => new Order(id));""");

        Assert.DoesNotContain("producedContentTypes:", emitted);
    }

    /// <remarks>
    /// One declared media type on a handler that writes its own bytes commits the response ahead
    /// of the handler, which is what makes a lambda that throws answer under the type it promised.
    /// </remarks>
    [VerifyTest]
    public void ALambdaReturningTextCommitsTheOneTypeItDeclares()
    {
        var emitted = Emitted("""routes.Get("/label", [Produces("text/plain")] () => "ok");""");

        Assert.Contains("""context.Response.ContentType = "text/plain";""", emitted);
    }

    /// <summary>
    /// The view writes the response. The attribute was ignored and the model serialized in its
    /// place, which is the disclosure <c>[Output&lt;T&gt;]</c> exists to prevent: a view usually
    /// renders a subset of what its model holds.
    /// </summary>
    [VerifyTest]
    public void ALambdaNamingAViewWritesThroughIt()
    {
        var emitted = Emitted("""routes.Get("/card", [Output<Card>] () => new Order(1));""");

        Assert.Contains("_outputFactory = static _ => new global::TestApp.Card()", emitted);
        Assert.Contains("context.Response.OutputFactory = _outputFactory;", emitted);
    }

    /// <remarks>
    /// The assignment the compiler binds, which is the one thing that makes "this view's model
    /// matches this handler's return type" a build error across a generator boundary.
    /// </remarks>
    [VerifyTest]
    public void AViewNamedOnALambdaIsCheckedAgainstWhatItReturns()
    {
        var emitted = Emitted("""routes.Get("/card", [Output<Card>] () => new Order(1));""");

        Assert.Contains(
            "IHardenedResponseOutput<global::TestApp.Order> _outputCheck_Invoke",
            emitted
        );
    }

    [VerifyTest]
    public void AnOperationNamingAViewPublishesWhatTheViewWrites()
    {
        var emitted = Emitted("""routes.Get("/card", [Output<Card>] () => new Order(1));""");

        Assert.Contains("""\"text/html\":{\"schema\":{\"type\":\"string\"}}""", emitted);
        Assert.DoesNotContain(
            """\"application/json\":{\"schema\":{\"$ref\":\"#/components/schemas/Order\"}""",
            emitted
        );
    }
}
