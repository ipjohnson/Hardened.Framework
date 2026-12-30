using System.Text.Json;
using System.Text.RegularExpressions;
using Hardened.Requests.Abstract.Attributes;
using Hardened.Requests.Runtime.Authorization;
using Hardened.Shared.Runtime.Attributes;
using Hardened.SourceGeneration.Testing;
using Hardened.Web.Runtime.Attributes;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Hardened.Web.SourceGenerator.Tests;

/// <summary>
/// An attribute on one declaration of a <c>partial</c> handler class applies to the routes in its
/// other declarations.
/// </summary>
/// <remarks>
/// The declarations are in two files rather than one. A semantic model covers one syntax tree, so
/// only an attribute in another file is one the handler's own model cannot bind.
/// </remarks>
public class PartialClassAttributeTests
{
    private static readonly Type[] Anchors =
    [
        typeof(GetAttribute), // Hardened.Web.Runtime
        typeof(FromBodyAttribute), // Hardened.Requests.Abstract
        typeof(AllowAnonymousAttribute), // Hardened.Requests.Runtime
        typeof(EnableAttribute<>), // Hardened.Shared.Runtime
    ];

    private const string Usings = """
        using Hardened.Requests.Abstract.Attributes;
        using Hardened.Requests.Abstract.Authorization;
        using Hardened.Requests.Abstract.Responses;
        using Hardened.Requests.Runtime.Authorization;
        using Hardened.Requests.Runtime.Filters;
        using Hardened.Requests.Runtime.RateLimiting;
        using Hardened.Requests.Runtime.Validation;
        using Hardened.Shared.Runtime.Attributes;
        using Hardened.Web.Runtime.Attributes;
        using Hardened.Web.Runtime.Routing;
        using ValidationModules;

        namespace TestApp;

        """;

    private const string GetB = """
        [Get("/b")]
        public string B() => "b";
        """;

    private static string Part(string attributes, string members) =>
        $$"""
            {{Usings}}
            {{attributes}}
            public partial class Things {
                {{members}}
            }
            """;

    private static string Application(string moduleAttributes) =>
        $$"""
            {{Usings}}
            [HttpAuthenticationScheme("bearer")]
            public sealed class BearerAuth : IAuthenticationScheme;

            [HardenedModule]
            {{GeneratedOpenApiDocument.EnableAttribute}}
            {{moduleAttributes}}
            public partial class TestApplication { }
            """;

    /// <summary>
    /// <c>Names.cs</c> declares its constants under a namespace only the attributed file imports,
    /// so an argument naming one binds in that file and nowhere else.
    /// </summary>
    private static Dictionary<string, string> Sources(
        string attributes,
        string members = GetB,
        string moduleAttributes = ""
    ) =>
        new()
        {
            ["Application.cs"] = Application(moduleAttributes),
            ["Names.cs"] = """
                namespace TestApp.Constants;

                public static class Names {
                    public const string Grant = "things:read";
                    public const string Csv = "text/csv";
                    public const int Budget = 1500;
                }
                """,
            ["Things.B.cs"] = Part("", members),
            ["Things.A.cs"] =
                "using TestApp.Constants;\n"
                + Part(attributes, "[Get(\"/a\")]\npublic string A() => \"a\";"),
        };

    private static GeneratorResult Generate(IReadOnlyDictionary<string, string> sources) =>
        GeneratorTestHarness
            .Run(sources, new IIncrementalGenerator[] { new WebLibrarySourceGenerator() }, Anchors)
            .AssertNoErrors();

    private static GeneratorResult Generate(
        string attributes,
        string members = GetB,
        string moduleAttributes = ""
    ) => Generate(Sources(attributes, members, moduleAttributes));

    /// <summary>The metadata array of the route in the file that carries no class attribute.</summary>
    private static string Metadata(GeneratorResult result, string handler = "Things_B")
    {
        var match = Regex.Match(
            result.SourceContaining(handler),
            @"_metadata\s*=\s*new object\[\]\s*\{(.*?)\};",
            RegexOptions.Singleline
        );

        Assert.True(match.Success, "No metadata array in the generated handler.");

        return match.Groups[1].Value;
    }

    private static JsonElement Operation(GeneratorResult result, string path = "/b") =>
        Operation(result.SourceContaining("OpenApiDocument"), path);

    private static JsonElement Operation(string documentSource, string path = "/b") =>
        JsonDocument
            .Parse(GeneratedOpenApiDocument.Extract(documentSource))
            .RootElement.GetProperty("paths")
            .GetProperty(path)
            .GetProperty("get")
            .Clone();

    private static string[] Statuses(JsonElement operation) =>
        operation
            .GetProperty("responses")
            .EnumerateObject()
            .Select(response => response.Name)
            .OrderBy(status => status, StringComparer.Ordinal)
            .ToArray();

    private static string[] Security(JsonElement operation) =>
        operation.TryGetProperty("security", out var security)
            ? security.EnumerateArray().Select(requirement => requirement.GetRawText()).ToArray()
            : [];

    #region authorization

    [VerifyTest]
    public void AnAuthorizationAttributeGuardsTheRoutesInTheOtherFile()
    {
        var result = Generate("[Authorize<BearerAuth>]\n[AuthorizeGrants(\"things:read\")]");

        Assert.Contains("AuthorizeAttribute<", Metadata(result));
        Assert.Contains("AuthorizeGrantsAttribute(\"things:read\")", Metadata(result));

        var operation = Operation(result);

        Assert.Equal(["{\"BearerAuth\":[]}"], Security(operation));
        Assert.Equal(["200", "401", "403"], Statuses(operation));
    }

    /// <summary>The route in the attributed file and the one in the other publish the same.</summary>
    [VerifyTest]
    public void TheRoutesOfBothFilesPublishTheSameRefusals()
    {
        var result = Generate("[Authorize<BearerAuth>]\n[AuthorizeGrants(\"things:read\")]");

        Assert.Equal(Statuses(Operation(result, "/a")), Statuses(Operation(result, "/b")));
        Assert.Equal(Security(Operation(result, "/a")), Security(Operation(result, "/b")));
    }

    [VerifyTest]
    public void AConstantArgumentIsBoundInTheFileThatWroteIt()
    {
        var result = Generate("[AuthorizeGrants(Names.Grant)]");

        Assert.Contains(
            "AuthorizeGrantsAttribute(global::TestApp.Constants.Names.Grant)",
            Metadata(result)
        );
        Assert.Contains("403", Statuses(Operation(result)));
    }

    /// <summary>
    /// The grant is a constant and the scheme is one whose requirement lists its grants, so the
    /// value itself has to be read in the other file for the document to carry it.
    /// </summary>
    [VerifyTest]
    public void AConstantGrantReachesTheRequirementsScopes()
    {
        var sources = Sources("[Authorize<OAuth>]\n[AuthorizeGrants(Names.Grant)]");

        sources["OAuth.cs"] =
            Usings
            + """
                [OAuth2AuthenticationScheme(OAuth2Flow.ClientCredentials, TokenUrl = "/token")]
                public sealed class OAuth : IAuthenticationScheme;
                """;

        Assert.Equal(["{\"OAuth\":[\"things:read\"]}"], Security(Operation(Generate(sources))));
    }

    [VerifyTest]
    public void AllowAnonymousCancelsAGrantOnAMethodInTheOtherFile()
    {
        var result = Generate(
            "[AllowAnonymous]",
            """
            [Get("/b")]
            [AuthorizeGrants("things:read")]
            public string B() => "b";
            """
        );

        Assert.Contains("AllowAnonymousAttribute", Metadata(result));
        Assert.Equal(["200"], Statuses(Operation(result)));
        Assert.Single(result.GeneratorDiagnostics.Where(d => d.Id == "HAUTH002"));
    }

    [VerifyTest]
    public void AllowAnonymousOnAMethodCancelsAGrantInTheOtherFile()
    {
        var result = Generate(
            "[AuthorizeGrants(\"things:read\")]",
            """
            [Get("/b")]
            [AllowAnonymous]
            public string B() => "b";
            """
        );

        Assert.Equal(["200"], Statuses(Operation(result)));
        Assert.Contains("403", Statuses(Operation(result, "/a")));
    }

    [VerifyTest]
    [Row("[AuthorizeGrants(\"things:read\")]")]
    [Row("[Authorize<BearerAuth>]")]
    [Row("[AllowAnonymous]")]
    public void AHandlerGuardedInTheOtherFileIsNotReported(string attribute)
    {
        var result = Generate(attribute, moduleAttributes: "[RequireAuthorization]");

        Assert.Empty(result.GeneratorDiagnostics.Where(d => d.Id == "HAUTH001"));
    }

    [VerifyTest]
    public void AHandlerGuardedInNeitherFileIsStillReported()
    {
        var result = Generate("", moduleAttributes: "[RequireAuthorization]");

        Assert.Equal(2, result.GeneratorDiagnostics.Count(d => d.Id == "HAUTH001"));
    }

    /// <summary>
    /// A scheme-shape attribute on a handler class is reported wherever it is written.
    /// </summary>
    [VerifyTest]
    public void AMisplacedSchemeAttributeInTheOtherFileIsReported()
    {
        var inOneFile = Generate("[HttpAuthenticationScheme(\"bearer\")]", members: "");
        var inTheOther = Generate("[HttpAuthenticationScheme(\"bearer\")]");

        Assert.Equal(
            inOneFile.GeneratorDiagnostics.Select(d => d.Id).Distinct(),
            inTheOther.GeneratorDiagnostics.Select(d => d.Id).Distinct()
        );
        Assert.NotEmpty(inTheOther.GeneratorDiagnostics);
    }

    #endregion

    #region what else a class declares

    [VerifyTest]
    public void AFilterReachesTheRoutesInTheOtherFile()
    {
        var result = Generate("[RateLimit(PermitLimit = 5)]");

        Assert.Contains("PermitLimit = 5", Metadata(result));
        Assert.Contains("429", Statuses(Operation(result)));
    }

    [VerifyTest]
    public void ATimeoutReachesTheRoutesInTheOtherFile()
    {
        var result = Generate("[Timeout(Milliseconds = Names.Budget, Status = 503)]");
        var operation = Operation(result);

        Assert.Contains("global::TestApp.Constants.Names.Budget", Metadata(result));
        Assert.Contains("1500", operation.GetProperty("x-hardened-timeout").GetRawText());
        Assert.Contains("503", Statuses(operation));
    }

    [VerifyTest]
    public void AMethodsOwnTimeoutBeatsTheOneInTheOtherFile()
    {
        var result = Generate(
            "[Timeout(Milliseconds = 1500)]",
            """
            [Get("/b")]
            [Timeout(Milliseconds = 60000)]
            public string B() => "b";
            """
        );

        var metadata = Metadata(result);

        Assert.True(
            metadata.IndexOf("60000", StringComparison.Ordinal)
                < metadata.IndexOf("1500", StringComparison.Ordinal),
            "A method's attributes must precede its class's, or nearest-wins resolution inverts."
        );
        Assert.Contains("60000", Operation(result).GetProperty("x-hardened-timeout").GetRawText());
    }

    [VerifyTest]
    public void AValidationModeReachesTheRoutesInTheOtherFile()
    {
        var result = Generate("[ValidationMode(ValidationStopMode.StopOnFirstError)]");

        Assert.Equal(
            "stop-on-first-error",
            Operation(result).GetProperty("x-hardened-validation").GetString()
        );
    }

    [VerifyTest]
    [Row("\"text/csv\"")]
    [Row("Names.Csv")]
    public void AContentTypeReachesTheRoutesInTheOtherFile(string argument)
    {
        var content = Operation(Generate($"[Produces({argument})]"))
            .GetProperty("responses")
            .GetProperty("200")
            .GetProperty("content");

        Assert.Equal(["text/csv"], content.EnumerateObject().Select(type => type.Name));
    }

    /// <summary>The class a lambda is registered in is its second rung, as a controller is.</summary>
    [VerifyTest]
    public void AContentTypeReachesALambdaRegisteredInTheOtherFile()
    {
        const string registration = """
            using System.Threading;
            using System.Threading.Tasks;
            using Hardened.Web.Runtime.Routing;

            namespace TestApp;

            public partial class ThingRoutes : IRouteRegistration {
                public ValueTask Register(IRouteRegistry routes, CancellationToken cancellationToken) {
                    routes.Get("/csv", () => "a,b");

                    return default;
                }
            }
            """;

        var sources = Sources("");

        sources["ThingRoutes.cs"] = registration;
        sources["ThingRoutes.Attributes.cs"] =
            "using TestApp.Constants;\n"
            + Usings
            + "[Produces(Names.Csv)] public partial class ThingRoutes { }";

        Assert.Contains("text/csv", Generate(sources).SourceContaining("RegisteredLambdas"));
    }

    [VerifyTest]
    public void ATagReachesTheRoutesInTheOtherFile()
    {
        var tags = Operation(Generate("[Tag(\"Inventory\")]")).GetProperty("tags");

        Assert.Equal(["Inventory"], tags.EnumerateArray().Select(tag => tag.GetString()));
    }

    [VerifyTest]
    public void ABasePathReachesTheRoutesInTheOtherFile()
    {
        var operation = Operation(Generate("[BasePath(\"/things\")]"), "/things/b");

        Assert.Equal(["200"], Statuses(operation));
    }

    [VerifyTest]
    public void ObsoleteDeprecatesTheRoutesInTheOtherFile()
    {
        var operation = Operation(Generate("[System.Obsolete]"));

        Assert.True(operation.GetProperty("deprecated").GetBoolean());
    }

    #endregion

    #region order

    /// <summary>
    /// Every route lists the class's attributes by file name, whichever file it is in and whichever
    /// the compiler was given first.
    /// </summary>
    [VerifyTest]
    [Row(false)]
    [Row(true)]
    public void DeclarationsAreReadInFileNameOrder(bool reversed)
    {
        var sources = Sources("[RateLimit(PermitLimit = 5)]");

        sources["Things.B.cs"] = Part("[Timeout(Milliseconds = 100)]", GetB);

        var ordered = reversed
            ? sources.Reverse().ToDictionary(pair => pair.Key, pair => pair.Value)
            : sources;

        var result = Generate(ordered);

        foreach (var metadata in new[] { Metadata(result, "Things_A"), Metadata(result) })
        {
            var inA = metadata.IndexOf("RateLimitAttribute", StringComparison.Ordinal);
            var inB = metadata.IndexOf("TimeoutAttribute", StringComparison.Ordinal);

            Assert.True(inA >= 0 && inB > inA, metadata);
        }
    }

    /// <summary>
    /// By the file's name rather than its path, because a checkout's path differs by machine.
    /// </summary>
    [VerifyTest]
    public void ADirectoryDoesNotDecideTheOrder()
    {
        var sources = Sources("");

        sources.Remove("Things.A.cs");
        sources["Zebra/Things.A.cs"] = Part("[RateLimit(PermitLimit = 5)]", "");
        sources["Things.B.cs"] = Part("[Timeout(Milliseconds = 100)]", GetB);

        var metadata = Metadata(Generate(sources));

        Assert.True(
            metadata.IndexOf("RateLimitAttribute", StringComparison.Ordinal)
                < metadata.IndexOf("TimeoutAttribute", StringComparison.Ordinal),
            metadata
        );
    }

    /// <summary>
    /// Two files of one name in two directories have an order of their own, so which the compiler
    /// was given first does not decide it.
    /// </summary>
    [VerifyTest]
    [Row(false)]
    [Row(true)]
    public void TwoFilesOfOneNameAreReadInOnePredictableOrder(bool reversed)
    {
        var sources = Sources("");

        sources["One/Things.cs"] = Part("[RateLimit(PermitLimit = 5)]", "");
        sources["Two/Things.cs"] = Part("[Timeout(Milliseconds = 100)]", "");

        var metadata = Metadata(
            Generate(
                reversed
                    ? sources.Reverse().ToDictionary(pair => pair.Key, pair => pair.Value)
                    : sources
            )
        );

        Assert.True(
            metadata.IndexOf("RateLimitAttribute", StringComparison.Ordinal)
                < metadata.IndexOf("TimeoutAttribute", StringComparison.Ordinal),
            metadata
        );
    }

    /// <summary>A header written on the class follows the same order as its filters.</summary>
    [VerifyTest]
    [Row(false)]
    [Row(true)]
    public void HeadersAreReadInFileNameOrder(bool reversed)
    {
        var sources = Sources("[AnswersHeader(200, \"X-First\")]");

        sources["Things.B.cs"] = Part("[AnswersHeader(200, \"X-Second\")]", GetB);

        var headers = Operation(
                Generate(
                    reversed
                        ? sources.Reverse().ToDictionary(pair => pair.Key, pair => pair.Value)
                        : sources
                )
            )
            .GetProperty("responses")
            .GetProperty("200")
            .GetProperty("headers");

        Assert.Equal(
            ["X-First", "X-Second"],
            headers.EnumerateObject().Select(header => header.Name)
        );
    }

    #endregion

    #region incremental

    /// <summary>
    /// Nothing in the file the route is in changed, so the cached output is only replaced when the
    /// model carries what the other file says.
    /// </summary>
    [VerifyTest]
    [Row("[AuthorizeGrants(\"things:read\")]", "[AuthorizeGrants(\"things:write\")]")]
    [Row("", "[AuthorizeGrants(\"things:read\")]")]
    public void EditingTheOtherFileRegeneratesTheRoute(string before, string after)
    {
        var result = Edit(before, after);
        var file = Assert.Single(result.FirstRun.Keys, key => key.Contains("Things_B"));

        Assert.NotEqual(result.FirstRun[file], result.SecondRun[file]);
        Assert.Equal(Generate(after).GeneratedSources[file], result.SecondRun[file]);
    }

    /// <summary>
    /// The operation in the untouched file is what is compared, because the document also changes
    /// for the route beside the edit.
    /// </summary>
    [VerifyTest]
    [Row("[AuthorizeGrants(\"things:read\")]", "")]
    [Row("[Tag(\"One\")]", "[Tag(\"Two\")]")]
    [Row("[Timeout(Milliseconds = 1)]", "[Timeout(Milliseconds = 2)]")]
    public void EditingTheOtherFileRegeneratesTheDocument(string before, string after)
    {
        var result = Edit(before, after);
        var file = Assert.Single(result.FirstRun.Keys, key => key.Contains("OpenApiDocument"));
        var second = Operation(result.SecondRun[file]).GetRawText();

        Assert.NotEqual(Operation(result.FirstRun[file]).GetRawText(), second);
        Assert.Equal(Operation(Generate(after)).GetRawText(), second);
    }

    private static IncrementalRunResult Edit(string before, string after) =>
        GeneratorTestHarness.RunIncremental(
            Sources(before),
            Sources(after),
            new IIncrementalGenerator[] { new WebLibrarySourceGenerator() },
            Anchors
        );

    [VerifyTest]
    public void ACommentInTheOtherFileRegeneratesNothing()
    {
        var result = Edit(
            "[AuthorizeGrants(\"things:read\")]",
            "// a comment\n[AuthorizeGrants(\"things:read\")]"
        );

        Assert.Equal(result.FirstRun, result.SecondRun);
        Assert.DoesNotContain(IncrementalStepRunReason.Modified, result.OutputReasons);
    }

    #endregion
}
