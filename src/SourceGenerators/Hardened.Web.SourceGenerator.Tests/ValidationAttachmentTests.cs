using Hardened.Requests.Abstract.Attributes;
using Hardened.Requests.Runtime.Validation;
using Hardened.SourceGeneration.Testing;
using Hardened.Web.Runtime.Attributes;
using Microsoft.CodeAnalysis;
using ValidationModules;
using Xunit;

namespace Hardened.Web.SourceGenerator.Tests;

/// <summary>
/// The two generators that have to agree, run together the way a real project runs them.
/// </summary>
/// <remarks>
/// <para>
/// The web generator emits a validator for a handler's <c>Parameters</c> class that calls the
/// validator the validation generator emits for the model - a type it cannot see, named by
/// convention. That is the whole risk in the arrangement, and running either generator alone hides
/// it: the web generator's output looks fine on its own and does not compile beside the other's.
/// So every case here ends at <see cref="GeneratorResult.AssertNoErrors"/>, which compiles both
/// generators' output together with the source.
/// </para>
/// </remarks>
public class ValidationAttachmentTests
{
    private static readonly Type[] Anchors =
    [
        typeof(GetAttribute), // Hardened.Web.Runtime
        typeof(FromBodyAttribute), // Hardened.Requests.Abstract
        typeof(ValidationFilterProvider<object>), // Hardened.Requests.Runtime
        typeof(IValidatorFor<object>), // ValidationModules.Runtime
    ];

    /// <summary>
    /// The handler class for <paramref name="name"/>, rather than the validator emitted beside it.
    /// </summary>
    /// <remarks>
    /// Both files are named after the handler, so a substring match on the hint name finds two.
    /// The validator is the one that says so.
    /// </remarks>
    private static string Handler(GeneratorResult result, string name)
    {
        var matches = result
            .GeneratedSources.Where(pair =>
                pair.Key.Contains(name) && !pair.Key.Contains("ParametersValidator")
            )
            .ToArray();

        Assert.True(
            matches.Length == 1,
            $"Expected exactly one handler file for '{name}', found {matches.Length}: "
                + string.Join(", ", matches.Select(pair => pair.Key))
        );

        return matches[0].Value;
    }

    private static GeneratorResult Generate(string source) =>
        GeneratorTestHarness.Run(
            new Dictionary<string, string> { ["Test.cs"] = source },
            new IIncrementalGenerator[]
            {
                new WebLibrarySourceGenerator(),
                ValidationModulesPackage.Generator(),
            },
            Anchors,
            buildProperties: ValidationModulesPackage.BuildProperties
        );

    private const string ConstrainedModel = """
        using System.Threading.Tasks;
        using ValidationModules.Constraints;
        using Hardened.Web.Runtime.Attributes;

        namespace TestApp;

        public class Order {
            [Required]
            [StringLength(20, Min = 3)]
            public string? Reference { get; set; }
        }

        """;

    /// <summary>
    /// The defect this closes. Nothing in the controller mentions validation, and the handler ends
    /// up carrying a filter that runs the model's constraints.
    /// </summary>
    [VerifyTest]
    public void AConstrainedBodyModelAttachesAFilter()
    {
        var result = Generate(
                ConstrainedModel
                    + """
                    public class OrderController {
                        [Post("/orders")]
                        public string Create(Order order) => order.Reference ?? "";
                    }
                    """
            )
            .AssertNoErrors();

        // Fully qualified from CSharpAuthor 2.0 on: the nested Parameters class is named by its
        // full name, because a bare name would be qualified to global:: and resolve nothing.
        var handler = Handler(result, "OrderController_Create");

        Assert.Contains("ValidationFilterProvider<global::", handler);
        Assert.Contains(".Parameters>", handler);
    }

    private static string? Validator(GeneratorResult result, string name) =>
        result
            .GeneratedSources.Where(pair =>
                pair.Key.Contains(name) && pair.Key.Contains("ParametersValidator")
            )
            .Select(pair => pair.Value)
            .SingleOrDefault();

    /// <summary>
    /// <c>[ValidateNever]</c> on the parameter binds the constrained model with no filter and no
    /// validator.
    /// </summary>
    [VerifyTest]
    public void AParameterMarkedValidateNeverAttachesNothing()
    {
        var result = Generate(
                ConstrainedModel
                    + """
                    public class OrderController {
                        [Post("/orders/echo")]
                        public string Echo(
                            [Hardened.Requests.Runtime.Validation.ValidateNever] Order order) =>
                            order.Reference ?? "";
                    }
                    """
            )
            .AssertNoErrors();

        var handler = Handler(result, "OrderController_Echo");

        Assert.DoesNotContain("ValidationFilterProvider<", handler);
        Assert.Null(Validator(result, "OrderController_Echo"));

        // Bound from the body, as it would be without the attribute. An attribute the binder does
        // not recognise would make it a custom binder, which answers 500 at run time.
        Assert.DoesNotContain("CustomAttributeData", handler);
    }

    /// <summary><c>[ValidateNever]</c> on the handler covers every parameter it binds.</summary>
    [VerifyTest]
    public void AHandlerMarkedValidateNeverAttachesNothing()
    {
        var result = Generate(
                ConstrainedModel
                    + """
                    public class OrderController {
                        [Post("/orders/echo")]
                        [Hardened.Requests.Runtime.Validation.ValidateNever]
                        public string Echo(Order order, [FromQueryString, Range(1, 10)] int count) =>
                            order.Reference ?? "";
                    }
                    """
            )
            .AssertNoErrors();

        Assert.DoesNotContain("ValidationFilterProvider<", Handler(result, "OrderController_Echo"));
        Assert.Null(Validator(result, "OrderController_Echo"));
    }

    /// <summary>
    /// Only the marked parameter is left out. A constrained parameter beside it is still validated.
    /// </summary>
    [VerifyTest]
    public void AParameterBesideAMarkedOneIsStillValidated()
    {
        var result = Generate(
                ConstrainedModel
                    + """
                    public class OrderController {
                        [Post("/orders/echo")]
                        public string Echo(
                            [Hardened.Requests.Runtime.Validation.ValidateNever] Order order,
                            [FromQueryString, Range(1, 10)] int count) =>
                            order.Reference ?? "";
                    }
                    """
            )
            .AssertNoErrors();

        Assert.Contains(
            "ValidationFilterProvider<global::",
            Handler(result, "OrderController_Echo")
        );

        var validator = Validator(result, "OrderController_Echo");

        Assert.NotNull(validator);
        Assert.Contains("count", validator);
        Assert.DoesNotContain("order", validator);
    }

    /// <summary>
    /// The parameters validator descends rather than checking anything itself: the constraints stay
    /// on the model, and its validator is the one that evaluates them.
    /// </summary>
    [VerifyTest]
    public void TheParametersValidatorDelegatesToTheModelValidator()
    {
        var result = Generate(
                ConstrainedModel
                    + """
                    public class OrderController {
                        [Post("/orders")]
                        public string Create(Order order) => order.Reference ?? "";
                    }
                    """
            )
            .AssertNoErrors();

        var validator = result.SourceContaining("ParametersValidator");

        Assert.Contains("new global::TestApp.OrderValidator()", validator);
        Assert.Contains("ctx.Push(\"order\")", validator);
    }

    private const string RulesDescribedModel = """
        using ValidationModules;
        using Hardened.Web.Runtime.Attributes;

        namespace TestApp;

        public class Shipment {
            public string? Carrier { get; set; }
            public int Weight { get; set; }
        }

        public class ShipmentRules : IValidationRulesFor<Shipment> {
            public static void Describe(ValidationRules<Shipment> rules, Shipment x) {
                rules.Require(x.Carrier);
                rules.Range(x.Weight, 1, 100);
            }
        }

        """;

    private const string ShipmentHandler = """
        using Hardened.Web.Runtime.Attributes;
        using Shipping;

        namespace TestApp.Handlers;

        public class ShipmentController {
            [Post("/shipments")]
            public string Create(Shipment shipment) => shipment.Carrier ?? "";
        }
        """;

    /// <summary>
    /// A model with no constraint attribute, whose rules are in a rules class, gets the filter and
    /// the descent an attributed model gets.
    /// </summary>
    [VerifyTest]
    public void ARulesClassModelAttachesAFilter()
    {
        var result = Generate(
                RulesDescribedModel
                    + """
                    public class ShipmentController {
                        [Post("/shipments")]
                        public string Create(Shipment shipment) => shipment.Carrier ?? "";
                    }
                    """
            )
            .AssertNoErrors();

        Assert.Contains(
            "ValidationFilterProvider<global::",
            Handler(result, "ShipmentController_Create")
        );
        Assert.Contains(
            "new global::TestApp.ShipmentValidator()",
            result.SourceContaining("ParametersValidator")
        );
    }

    /// <summary>
    /// A model from a library that keeps its rules class beside it. The rules class is not in this
    /// compilation, so the validator the library's build emitted is what says the model has one.
    /// </summary>
    [VerifyTest]
    public void ARulesClassModelFromALibraryAttachesAFilter()
    {
        var library = Library(
            RulesDescribedModel.Replace("namespace TestApp;", "namespace Shipping;"),
            ValidationModulesPackage.Generator()
        );

        var result = GenerateAgainst(ShipmentHandler, library).AssertNoErrors();

        Assert.Contains(
            "ValidationFilterProvider<global::",
            Handler(result, "ShipmentController_Create")
        );
        Assert.Contains(
            "new global::Shipping.ShipmentValidator()",
            result.SourceContaining("ParametersValidator")
        );
    }

    /// <summary>
    /// A rules class in this project for a model a library declares. ValidationModules emits the
    /// validator here, in the model's namespace.
    /// </summary>
    [VerifyTest]
    public void ARulesClassForALibraryModelAttachesAFilter()
    {
        var library = Library(
            """
            namespace Shipping;

            public class Shipment {
                public string? Carrier { get; set; }
            }
            """
        );

        var result = GenerateAgainst(
                ShipmentHandler
                    + """

                    public class ShipmentRules : ValidationModules.IValidationRulesFor<Shipment> {
                        public static void Describe(
                            ValidationModules.ValidationRules<Shipment> rules, Shipment x) {
                            rules.Require(x.Carrier);
                        }
                    }
                    """,
                library
            )
            .AssertNoErrors();

        Assert.Contains(
            "ValidationFilterProvider<global::",
            Handler(result, "ShipmentController_Create")
        );
        Assert.Contains(
            "new global::Shipping.ShipmentValidator()",
            result.SourceContaining("ParametersValidator")
        );
    }

    /// <summary>
    /// A library class named like a validator that is not an <c>IValidatorFor</c> of the model is
    /// not called as one. A FluentValidation <c>ShipmentValidator</c> beside a <c>Shipment</c> has
    /// this shape.
    /// </summary>
    [VerifyTest]
    public void ALibraryClassNamedLikeAValidatorIsNotCalled()
    {
        var library = Library(
            """
            namespace Shipping;

            public class Shipment {
                public string? Carrier { get; set; }
            }

            public class ShipmentValidator {
                public bool Check(Shipment shipment) => shipment.Carrier != null;
            }
            """
        );

        var result = GenerateAgainst(ShipmentHandler, library).AssertNoErrors();

        Assert.DoesNotContain(
            "ValidationFilterProvider",
            Handler(result, "ShipmentController_Create")
        );
    }

    /// <summary>
    /// <paramref name="source"/> compiled as a library, with <paramref name="generators"/> run over
    /// it the way the library's own build would run them.
    /// </summary>
    private static MetadataReference Library(
        string source,
        params IIncrementalGenerator[] generators
    ) =>
        GeneratorTestHarness
            .Run(
                new Dictionary<string, string> { ["Library.cs"] = source },
                generators,
                Anchors,
                buildProperties: ValidationModulesPackage.BuildProperties,
                assemblyName: "Shipping"
            )
            .AssertNoErrors()
            .Compilation.ToMetadataReference();

    private static GeneratorResult GenerateAgainst(string source, MetadataReference library) =>
        GeneratorTestHarness.Run(
            new Dictionary<string, string> { ["Test.cs"] = source },
            new IIncrementalGenerator[]
            {
                new WebLibrarySourceGenerator(),
                ValidationModulesPackage.Generator(),
            },
            Anchors,
            buildProperties: ValidationModulesPackage.BuildProperties,
            additionalReferences: [library]
        );

    /// <summary>
    /// A handler whose types constrain nothing gets nothing. Attaching everywhere would put the
    /// cost on requests with nothing to check, and would make the case above unfalsifiable.
    /// </summary>
    [VerifyTest]
    public void AnUnconstrainedHandlerGetsNoFilter()
    {
        var result = Generate(
                """
                using Hardened.Web.Runtime.Attributes;

                namespace TestApp;

                public class Plain { public string? Name { get; set; } }

                public class PlainController {
                    [Post("/plain")]
                    public string Create(Plain plain) => plain.Name ?? "";
                }
                """
            )
            .AssertNoErrors();

        Assert.DoesNotContain(
            "ValidationFilterProvider",
            Handler(result, "PlainController_Create")
        );
    }

    /// <summary>
    /// Without the validation generator, nothing emits validators - so attaching one would name a
    /// type that does not exist and fail the build of a project that never asked for validation.
    /// </summary>
    /// <remarks>
    /// The web generator asks rather than assumes, through a build property the validation
    /// generator's package makes visible to the compiler. This runs the web generator alone, which is
    /// exactly the shape of a consumer who references it and not the other.
    /// </remarks>
    [VerifyTest]
    public void WithoutTheValidationGeneratorNothingIsAttached()
    {
        var result = GeneratorTestHarness
            .Run(
                ConstrainedModel
                    + """
                    public class OrderController {
                        [Post("/orders")]
                        public string Create(Order order) => order.Reference ?? "";
                    }
                    """,
                new WebLibrarySourceGenerator(),
                Anchors
            )
            .AssertNoErrors();

        Assert.DoesNotContain(
            "ValidationFilterProvider",
            Handler(result, "OrderController_Create")
        );
    }

    /// <summary>
    /// A constraint on the parameter itself is compiled into the parameters validator and the
    /// handler carries the filter that runs it. This was HRDV001, a warning that the constraint was
    /// not compiled at all; the front end that reads a property's constraints reads a parameter's
    /// through the same two entry points, so there is nothing left to warn about.
    /// </summary>
    [VerifyTest]
    public void AConstraintOnAPathParameterIsCompiledIntoTheParametersValidator()
    {
        var result = Generate(
                """
                using ValidationModules.Constraints;
                using Hardened.Web.Runtime.Attributes;

                namespace TestApp;

                public class ItemController {
                    [Get("/items/{id}")]
                    public string ItemById([StringLength(3, Min = 3)] string id) => id;
                }
                """
            )
            .AssertNoErrors();

        Assert.DoesNotContain(
            result.GeneratorDiagnostics,
            diagnostic => diagnostic.Id == "HRDV001"
        );
        Assert.Contains(
            "ValidationFilterProvider<global::",
            Handler(result, "ItemController_ItemById")
        );

        var validator = result.SourceContaining("ParametersValidator");

        Assert.Contains("\"id\"", validator);
    }

    /// <summary>
    /// A query or header parameter is pathed under the name the caller sent, not the C# name, the
    /// way a binding failure already is.
    /// </summary>
    [VerifyTest]
    public void AConstraintOnAQueryOrHeaderParameterIsPathedByItsBindingName()
    {
        var result = Generate(
                """
                using ValidationModules.Constraints;
                using Hardened.Web.Runtime.Attributes;

                namespace TestApp;

                public class RateController {
                    [Get("/rates")]
                    public string Read(
                        [FromQueryString("p")] [Range(Min = 2, Max = 8)] int precision,
                        [FromHeader("X-Region")] [StringLength(2, Min = 2)] string region) => region;
                }
                """
            )
            .AssertNoErrors();

        var validator = result.SourceContaining("ParametersValidator");

        Assert.Contains("\"p\"", validator);
        Assert.Contains("\"X-Region\"", validator);
        Assert.DoesNotContain("\"precision\"", validator);
    }

    /// <summary>
    /// A constraint on the parameter and a constrained body on the same handler compile into one
    /// validator: the parameter is checked where it is, and the body is descended into.
    /// </summary>
    [VerifyTest]
    public void AParameterConstraintAndAConstrainedBodyCompileTogether()
    {
        var result = Generate(
                ConstrainedModel
                    + """
                    public class OrderController {
                        [Post("/orders/{id}")]
                        public string Replace([StringLength(3, Min = 3)] string id, Order order) => id;
                    }
                    """
            )
            .AssertNoErrors();

        var validator = result.SourceContaining("ParametersValidator");

        Assert.Contains("\"id\"", validator);
        Assert.Contains("new global::TestApp.OrderValidator()", validator);
    }

    /// <summary>
    /// A constraint that does not fit the parameter's type is ValidationModules' diagnostic, under
    /// its own id, exactly as it would be on a property - because it is the same front end saying
    /// so.
    /// </summary>
    [VerifyTest]
    public void AConstraintThatDoesNotFitTheParameterTypeIsReportedByValidationModules()
    {
        var result = Generate(
            """
            using ValidationModules.Constraints;
            using Hardened.Web.Runtime.Attributes;

            namespace TestApp;

            public class ItemController {
                [Get("/items/{id}")]
                public string ItemById([Range(Min = 1, Max = 5)] string id) => id;
            }
            """
        );

        Assert.Contains(
            result.GeneratorDiagnostics,
            diagnostic => diagnostic.Id.StartsWith("VM") && diagnostic.GetMessage().Contains("id")
        );
    }

    /// <summary>
    /// The one shape refused here rather than read: a condition names a member of the model the
    /// constraint sits on, and a parameter sits on no model.
    /// </summary>
    [VerifyTest]
    public void AConditionOnAParameterConstraintIsAnError()
    {
        var result = Generate(
            """
            using ValidationModules.Constraints;
            using Hardened.Web.Runtime.Attributes;

            namespace TestApp;

            public class ItemController {
                [Get("/items/{id}")]
                public string ItemById([StringLength(3, Min = 3, When = "IsStrict")] string id) => id;
            }
            """
        );

        var diagnostic = Assert.Single(result.GeneratorDiagnostics, d => d.Id == "HRDV005");

        Assert.Equal(DiagnosticSeverity.Error, diagnostic.Severity);
        Assert.Contains("'When'", diagnostic.GetMessage());
        Assert.Contains("'id'", diagnostic.GetMessage());
    }

    /// <summary>
    /// And it does not take over the parameter's binding on the way. Every attribute the generator
    /// does not recognise is emitted as a custom binder, so before constraints were recognised this
    /// handler bound <c>id</c> from a <c>StringLength</c> attribute rather than from the route.
    /// </summary>
    [VerifyTest]
    public void AConstraintOnAParameterDoesNotChangeHowItBinds()
    {
        var result = Generate(
                """
                using ValidationModules.Constraints;
                using Hardened.Web.Runtime.Attributes;

                namespace TestApp;

                public class ItemController {
                    [Get("/items/{id}")]
                    public string ItemById([StringLength(3, Min = 3)] string id) => id;
                }
                """
            )
            .AssertNoErrors();

        var handler = Handler(result, "ItemController_ItemById");

        Assert.Contains("PathTokens", handler);
        Assert.DoesNotContain("CustomAttributeData", handler);
    }
}
