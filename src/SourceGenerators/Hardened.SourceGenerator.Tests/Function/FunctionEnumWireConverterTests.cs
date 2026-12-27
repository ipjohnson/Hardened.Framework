using Hardened.SourceGeneration.Testing;
using Hardened.SourceGenerator.Tests.Infrastructure;
using Xunit;

namespace Hardened.SourceGenerator.Tests.Function;

/// <summary>
/// The enum converters the function generator writes, which <c>Web/EnumWireConverterTests</c>
/// covers for the routing table.
/// </summary>
/// <remarks>
/// Only the routing table wrote them, so a function read an enum only as its number. A message
/// that shared an enum with an API carried the string the API publishes, and every one of them
/// was refused.
/// </remarks>
public class FunctionEnumWireConverterTests
{
    private const string FunctionHandlers = "TestApplication.FunctionHandlers";

    private const string Converters = "TestApplication.FunctionJsonEnums";

    private const string SpeedTypes = """
        public enum Speed { Normal, Rush }

        public class Order {
            public string Id { get; set; } = "";

            public Speed Speed { get; set; }
        }
        """;

    [VerifyTest]
    public void AnEnumInAMessageGetsAConverterCarryingItsValues()
    {
        var handlers = FunctionGeneratorHarness
            .Generate(
                FunctionGeneratorHarness.Application(
                    "[HardenedFunction] public void Handle(Order order) { }",
                    SpeedTypes
                )
            )
            .AssertNoErrors()
            .SourceContaining(Converters);

        Assert.Contains("class FunctionJsonEnums", handlers);
        Assert.Contains("class SpeedWireConverter", handlers);
        Assert.Contains("\"rush\" => global::TestApp.Speed.Rush", handlers);
        Assert.Contains("global::TestApp.Speed.Rush => \"rush\"", handlers);
    }

    [VerifyTest]
    public void TheResolverAndTheStringConvertersAreRegistered()
    {
        var handlers = FunctionGeneratorHarness
            .Generate(
                FunctionGeneratorHarness.Application(
                    "[HardenedFunction] public void Handle(Order order) { }",
                    SpeedTypes
                )
            )
            .AssertNoErrors()
            .SourceContaining(FunctionHandlers);

        Assert.Contains(
            "IJsonTypeInfoResolver), "
                + "global::TestApp.TestApplication.FunctionJsonEnums.Resolver.Instance",
            handlers
        );
        Assert.Contains(
            "foreach (var stringConverter in "
                + "global::TestApp.TestApplication.FunctionJsonEnums.StringConverters)",
            handlers
        );
    }

    /// <summary>
    /// An invoke function's answer goes back to its caller as JSON, so an enum it returns needs
    /// the same vocabulary as one it binds.
    /// </summary>
    [VerifyTest]
    public void AnEnumInAReturnedValueGetsAConverter()
    {
        var handlers = FunctionGeneratorHarness
            .Generate(
                FunctionGeneratorHarness.Application(
                    "[HardenedFunction] public Receipt Handle(string id) => new();",
                    """
                    public enum Outcome { Placed, OnHold }

                    public class Receipt {
                        public Outcome Outcome { get; set; }
                    }
                    """
                )
            )
            .AssertNoErrors()
            .SourceContaining(Converters);

        Assert.Contains("global::TestApp.Outcome.OnHold => \"onHold\"", handlers);
    }

    /// <summary>
    /// The naming rules are the routing table's: the enum's own attribute wins.
    /// </summary>
    [VerifyTest]
    public void ADeclaredNamingOverridesTheDefault()
    {
        var handlers = FunctionGeneratorHarness
            .Generate(
                FunctionGeneratorHarness.Application(
                    "[HardenedFunction] public void Handle(Shipment shipment) { }",
                    """
                    [JsonEnumNaming(EnumNaming.KebabCaseLower)]
                    public enum Shipping { NextDay, TwoDay }

                    public class Shipment {
                        public Shipping Shipping { get; set; }
                    }
                    """
                )
            )
            .AssertNoErrors()
            .SourceContaining(Converters);

        Assert.Contains("=> \"next-day\"", handlers);
        Assert.DoesNotContain("=> \"nextDay\"", handlers);
    }

    /// <summary>
    /// A value read from the invocation's context is text, so it binds through the string
    /// converter rather than the JSON one.
    /// </summary>
    [VerifyTest]
    public void AnEnumBoundFromTheContextGetsAStringConverter()
    {
        var handlers = FunctionGeneratorHarness
            .Generate(
                FunctionGeneratorHarness.Application(
                    "[HardenedFunction] public void Handle([FromContext(\"speed\")] Speed speed) { }",
                    SpeedTypes + FunctionGeneratorHarness.FromContextAttributeDeclaration
                )
            )
            .AssertNoErrors()
            .SourceContaining(Converters);

        Assert.Contains("DelegatingStringConverter<global::TestApp.Speed>", handlers);
    }

    [VerifyTest]
    public void NoEnumInAMessageEmitsNoContainer()
    {
        var result = FunctionGeneratorHarness
            .Generate(
                FunctionGeneratorHarness.Application(
                    "[HardenedFunction] public void Handle(DataModel model) { }",
                    FunctionGeneratorHarness.SupportTypes
                )
            )
            .AssertNoErrors();

        Assert.DoesNotContain(
            result.GeneratedSources.Values,
            source => source.Contains("class FunctionJsonEnums")
        );
    }

    /// <summary>
    /// One entry point serving routes and triggers, which Cloud Run does. Each generator writes
    /// its own container, and one enum reached by both is written in each.
    /// </summary>
    [VerifyTest]
    public void AnApplicationWithRoutesAndFunctionsCompiles()
    {
        var result = GeneratorTestHarness
            .Run(
                new Dictionary<string, string>
                {
                    ["Test.cs"] = """
                    using Hardened.Requests.Abstract.Attributes;
                    using Hardened.Shared.Runtime.Attributes;
                    using Hardened.Web.Runtime.Attributes;

                    namespace TestApp;

                    [HardenedModule]
                    public partial class TestApplication { }

                    public enum Speed { Normal, Rush }

                    public class Order {
                        public Speed Speed { get; set; }
                    }

                    public class OrderController {
                        [Get("/orders")]
                        public Order Get() => new();
                    }

                    public class OrderFunctions {
                        [HardenedFunction] public void Handle(Order order) { }
                    }
                    """,
                },
                [new RequestGenerator(), new FunctionGenerator()],
                RequestGeneratorHarness.Anchors.Concat(FunctionGeneratorHarness.Anchors).ToArray()
            )
            .AssertNoErrors();

        Assert.Contains("class JsonEnums", result.SourceContaining("TestApplication.Routing"));
        Assert.Contains("class FunctionJsonEnums", result.SourceContaining(Converters));
    }
}
