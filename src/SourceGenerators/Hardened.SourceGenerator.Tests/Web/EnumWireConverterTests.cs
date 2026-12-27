using System.Text.Json;
using Hardened.SourceGeneration.Testing;
using Hardened.SourceGenerator.Tests.Infrastructure;
using Hardened.Web.Runtime.Responses;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Hardened.SourceGenerator.Tests.Web;

/// <summary>
/// The converters the build writes for a code-first application's enums, compiled rather than
/// string-matched.
/// </summary>
/// <remarks>
/// <para>
/// The vocabulary itself is covered in <c>Shared/EnumWireNamingTests</c> and the behaviour end to
/// end in <c>Hardened.IntegrationTests.WebApp.SUT</c>. These cover the step between: turning a
/// resolved vocabulary into C# that builds, in the same file as the routing table.
/// </para>
/// <para>
/// Held here as well as end to end because a generator runs during a build rather than inside a
/// test process. Everything it emits is exercised when the integration application compiles, and
/// none of that is the generator's own code being executed under test - so an emitter can be
/// entirely wrong in a way only a shipped application would show.
/// </para>
/// </remarks>
public class EnumWireConverterTests
{
    private static string Application(string body) =>
        $$"""
            using System;
            using System.Collections.Generic;
            using System.Threading.Tasks;
            using Hardened.Requests.Abstract.Attributes;
            using Hardened.Shared.Runtime.Attributes;
            using Hardened.Web.Runtime.Attributes;

            namespace TestApp;

            [HardenedModule]
            public partial class Application { }

            {{body}}
            """;

    private const string PriorityController = """
        public enum Priority { Low, InProgress }

        public record Ticket(Priority Priority);

        public class TicketController {
            [Get("/tickets")]
            public Ticket Get() => new(Priority.Low);
        }
        """;

    [VerifyTest]
    public void AnEnumOnTheWireGetsAConverterCarryingItsValues()
    {
        var routing = RequestGeneratorHarness
            .Generate(Application(PriorityController))
            .AssertNoErrors()
            .SourceContaining("Application.Routing");

        Assert.Contains("class PriorityWireConverter", routing);
        Assert.Contains("=> \"inProgress\"", routing);
        Assert.Contains("\"inProgress\" => global::TestApp.Priority.InProgress", routing);
    }

    /// <summary>
    /// The dictionary-key half. System.Text.Json reads and writes a key through the property-name
    /// overrides and refuses the type as a key when a converter has none, so a converter that only
    /// read and wrote values broke every enum-keyed dictionary the moment it was registered.
    /// </summary>
    [VerifyTest]
    public void AnEnumOnTheWireGetsAConverterForDictionaryKeys()
    {
        var routing = RequestGeneratorHarness
            .Generate(Application(PriorityController))
            .AssertNoErrors()
            .SourceContaining("Application.Routing");

        Assert.Contains("ReadAsPropertyName", routing);
        Assert.Contains("WriteAsPropertyName", routing);
        Assert.Contains("writer.WritePropertyName(wire);", routing);
    }

    /// <summary>
    /// The binder's half. A path or query value is text and never reaches a JSON converter, so the
    /// same vocabulary has to be registered for it separately.
    /// </summary>
    [VerifyTest]
    public void AnEnumOnTheWireGetsAStringConverterForTheBinder()
    {
        var routing = RequestGeneratorHarness
            .Generate(Application(PriorityController))
            .AssertNoErrors()
            .SourceContaining("Application.Routing");

        Assert.Contains("TryParseWire", routing);
        Assert.Contains("DelegatingStringConverter<global::TestApp.Priority>", routing);
    }

    [VerifyTest]
    public void AnEnumOnTheWireGetsAToWireForMessages()
    {
        var routing = RequestGeneratorHarness
            .Generate(Application(PriorityController))
            .AssertNoErrors()
            .SourceContaining("Application.Routing");

        Assert.Contains("public static string ToWire(global::TestApp.Priority value)", routing);
    }

    [VerifyTest]
    public void TheResolverAndTheStringConvertersAreRegistered()
    {
        var routing = RequestGeneratorHarness
            .Generate(Application(PriorityController))
            .AssertNoErrors()
            .SourceContaining("Application.Routing");

        Assert.Contains(
            "IJsonTypeInfoResolver), global::TestApp.Application.JsonEnums.Resolver.Instance",
            routing
        );
        Assert.Contains(
            "foreach (var stringConverter in global::TestApp.Application.JsonEnums.StringConverters)",
            routing
        );
    }

    [VerifyTest]
    public void ADeclaredNamingOverridesTheDefault()
    {
        var routing = RequestGeneratorHarness
            .Generate(
                Application(
                    """
                    [JsonEnumNaming(EnumNaming.KebabCaseLower)]
                    public enum Shipping { NextDay, TwoDay }

                    public record Order(Shipping Shipping);

                    public class OrderController {
                        [Get("/orders")]
                        public Order Get() => new(Shipping.NextDay);
                    }
                    """
                )
            )
            .AssertNoErrors()
            .SourceContaining("Application.Routing");

        Assert.Contains("=> \"next-day\"", routing);
        Assert.DoesNotContain("=> \"nextDay\"", routing);
    }

    /// <summary>
    /// An assembly-wide default, and one enum opting back out of it.
    /// </summary>
    [VerifyTest]
    public void AnAssemblyDefaultAppliesAndAnEnumCanOptOut()
    {
        // Written out rather than through Application(), because an assembly attribute has to
        // precede every other element in the file - after the namespace it is CS1730.
        var routing = RequestGeneratorHarness
            .Generate(
                """
                using System;
                using Hardened.Requests.Abstract.Attributes;
                using Hardened.Shared.Runtime.Attributes;
                using Hardened.Web.Runtime.Attributes;

                [assembly: JsonEnumNaming(EnumNaming.SnakeCaseUpper)]

                namespace TestApp;

                [HardenedModule]
                public partial class Application { }

                public enum Priority { InProgress }

                [JsonEnumNaming(EnumNaming.MemberName)]
                public enum LegacyCode { AB12 }

                public record Ticket(Priority Priority, LegacyCode Code);

                public class TicketController {
                    [Get("/tickets")]
                    public Ticket Get() => new(Priority.InProgress, LegacyCode.AB12);
                }
                """
            )
            .AssertNoErrors()
            .SourceContaining("Application.Routing");

        Assert.Contains("=> \"IN_PROGRESS\"", routing);
        Assert.Contains("=> \"AB12\"", routing);
    }

    /// <summary>
    /// A flags enum has no single member to name, and a framework enum's vocabulary is not this
    /// application's to redefine - so neither gets a converter.
    /// </summary>
    [VerifyTest]
    public void AFlagsEnumIsLeftAlone()
    {
        var result = RequestGeneratorHarness
            .Generate(
                Application(
                    """
                    [Flags]
                    public enum Access { None = 0, Read = 1, Write = 2 }

                    public record Grant(Access Access);

                    public class GrantController {
                        [Get("/grants")]
                        public Grant Get() => new(Access.Read);
                    }
                    """
                )
            )
            .AssertNoErrors();

        Assert.DoesNotContain(
            result.GeneratedSources.Values,
            source => source.Contains("AccessWireConverter")
        );
    }

    [VerifyTest]
    public void AFrameworkEnumIsLeftAlone()
    {
        var result = RequestGeneratorHarness
            .Generate(
                Application(
                    """
                    public record Job(System.Threading.Tasks.TaskStatus Status);

                    public class JobController {
                        [Get("/jobs")]
                        public Job Get() => new(System.Threading.Tasks.TaskStatus.Running);
                    }
                    """
                )
            )
            .AssertNoErrors();

        Assert.DoesNotContain(
            result.GeneratedSources.Values,
            source => source.Contains("TaskStatusWireConverter")
        );
    }

    /// <summary>
    /// A shared model library, compiled to metadata so the application has no syntax for it.
    /// </summary>
    private static MetadataReference ModelLibrary(
        string assemblyName,
        string assemblyAttribute = ""
    ) =>
        GeneratorTestHarness
            .CompileLibrary(
                $$"""
                using Hardened.Requests.Abstract.Attributes;

                {{assemblyAttribute}}

                namespace SharedModels;

                public enum Shade { Light, DarkGrey }

                public record Paint(string Name, Shade Shade);
                """,
                assemblyName,
                RequestGeneratorHarness.Anchors
            )
            .Reference;

    private static string PaintApplication(
        string assemblyAttribute = "",
        string moduleAttributes = ""
    ) =>
        $$"""
            using Hardened.Requests.Abstract.Attributes;
            using Hardened.Shared.Runtime.Attributes;
            using Hardened.Web.Runtime.Attributes;
            using SharedModels;

            {{assemblyAttribute}}

            namespace TestApp;

            [HardenedModule]
            {{moduleAttributes}}
            public partial class Application { }

            public class PaintController {
                [Get("/paint")]
                public Paint Get() => new("night", Shade.DarkGrey);

                [Get("/paint/by-shade")]
                public string ByShade([FromQueryString] Shade shade) => shade.ToString();
            }
            """;

    /// <summary>
    /// An enum a library declares, reached through a record the library declares. It had no
    /// converter unless the library declared <c>[assembly: JsonEnumNaming]</c>, so it went out as
    /// a number under a document that published strings.
    /// </summary>
    [VerifyTest]
    public void AnEnumFromAReferencedAssemblyGetsAConverter()
    {
        var routing = RequestGeneratorHarness
            .Generate(PaintApplication(), [ModelLibrary("ReferencedEnumDefault")])
            .AssertNoErrors()
            .SourceContaining("Application.Routing");

        Assert.Contains("class ShadeWireConverter", routing);
        Assert.Contains("=> \"darkGrey\"", routing);
        Assert.Contains("\"darkGrey\" => global::SharedModels.Shade.DarkGrey", routing);
        Assert.Contains("DelegatingStringConverter<global::SharedModels.Shade>", routing);
    }

    [VerifyTest]
    public void TheApplicationsNamingAppliesToAReferencedEnum()
    {
        var routing = RequestGeneratorHarness
            .Generate(
                PaintApplication("[assembly: JsonEnumNaming(EnumNaming.KebabCaseLower)]"),
                [ModelLibrary("ReferencedEnumApplicationNaming")]
            )
            .AssertNoErrors()
            .SourceContaining("Application.Routing");

        Assert.Contains("=> \"dark-grey\"", routing);
    }

    /// <summary>
    /// A library that declared a default keeps it in every application that serves its types.
    /// </summary>
    [VerifyTest]
    public void AReferencedAssemblysOwnNamingWins()
    {
        var routing = RequestGeneratorHarness
            .Generate(
                PaintApplication("[assembly: JsonEnumNaming(EnumNaming.KebabCaseLower)]"),
                [
                    ModelLibrary(
                        "ReferencedEnumLibraryNaming",
                        "[assembly: JsonEnumNaming(EnumNaming.SnakeCaseUpper)]"
                    ),
                ]
            )
            .AssertNoErrors()
            .SourceContaining("Application.Routing");

        Assert.Contains("=> \"DARK_GREY\"", routing);
        Assert.DoesNotContain("=> \"dark-grey\"", routing);
    }

    /// <summary>
    /// The document publishes the values the converter writes, for the body and the parameter.
    /// </summary>
    [VerifyTest]
    public void TheDocumentPublishesTheReferencedEnumsWireValues()
    {
        var document = Document(
            RequestGeneratorHarness
                .Generate(
                    PaintApplication(moduleAttributes: EnableDocument),
                    [ModelLibrary("ReferencedEnumDocument")]
                )
                .AssertNoErrors()
        );

        var schemas = document.GetProperty("components").GetProperty("schemas");

        Assert.Equal(
            new[] { "light", "darkGrey" },
            schemas
                .GetProperty("Shade")
                .GetProperty("enum")
                .EnumerateArray()
                .Select(value => value.GetString())
        );
        Assert.Equal(
            "#/components/schemas/Shade",
            schemas
                .GetProperty("Paint")
                .GetProperty("properties")
                .GetProperty("shade")
                .GetProperty("$ref")
                .GetString()
        );
    }

    /// <summary>
    /// An enum with no converter goes out as its number, and the document says so. It published a
    /// string enum of member names that the wire never carried.
    /// </summary>
    [VerifyTest]
    public void AnEnumWithNoConverterIsPublishedAsItsNumber()
    {
        var document = Document(
            RequestGeneratorHarness
                .Generate(
                    Application(
                            """
                            [Flags]
                            public enum Access { None = 0, Read = 1, Write = 2 }

                            public record Job(System.Threading.Tasks.TaskStatus Status, Access Access);

                            public class JobController {
                                [Get("/jobs")]
                                public Job Get() => new(System.Threading.Tasks.TaskStatus.Running, Access.Read);
                            }
                            """
                        )
                        .Replace("[HardenedModule]", "[HardenedModule]\n" + EnableDocument)
                )
                .AssertNoErrors()
        );

        var schemas = document.GetProperty("components").GetProperty("schemas");
        var properties = schemas.GetProperty("Job").GetProperty("properties");

        Assert.Equal("integer", properties.GetProperty("status").GetProperty("type").GetString());
        Assert.Equal("integer", properties.GetProperty("access").GetProperty("type").GetString());
        Assert.False(schemas.TryGetProperty("TaskStatus", out _));
        Assert.False(schemas.TryGetProperty("Access", out _));
    }

    private const string EnableDocument =
        "[Hardened.Shared.Runtime.Attributes.Enable<"
        + "Hardened.Web.Runtime.OpenApi.OpenApiDocumentPublishing>]";

    private static JsonElement Document(GeneratorResult result) =>
        JsonDocument
            .Parse(OpenApiDocumentEmissionTests.Extract(result.SourceContaining("OpenApiDocument")))
            .RootElement;

    /// <summary>
    /// An application with no enum on the wire carries no container at all, rather than an empty
    /// one and two registrations that iterate nothing.
    /// </summary>
    [VerifyTest]
    public void NoEnumOnTheWireEmitsNoContainer()
    {
        var result = RequestGeneratorHarness
            .Generate(
                Application(
                    """
                    public class PlainController {
                        [Get("/plain")]
                        public string Get() => "x";
                    }
                    """
                )
            )
            .AssertNoErrors();

        Assert.DoesNotContain(
            result.GeneratedSources.Values,
            source => source.Contains("class JsonEnums")
        );
    }
}
