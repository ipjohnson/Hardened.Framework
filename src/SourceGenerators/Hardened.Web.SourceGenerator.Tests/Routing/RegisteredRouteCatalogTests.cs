using Hardened.Requests.Abstract.Attributes;
using Hardened.SourceGeneration.Testing;
using Hardened.Web.Runtime.Attributes;
using Microsoft.CodeAnalysis;
using Xunit;

namespace Hardened.Web.SourceGenerator.Tests.Routing;

/// <summary>
/// The catalog a route registered at startup resolves its handler through.
/// </summary>
/// <remarks>
/// <para>
/// The split the feature rests on: the route is data and the handler is compiled code. What is
/// emitted here is a factory per handler keyed by the controller method it came from, plus the
/// three build-time facts a runtime table cannot read anywhere else - the case rule, the base
/// path, and the constraints the application declared.
/// </para>
/// <para>
/// The gate matters as much as the contents. An application that registers nothing at run time has
/// to generate exactly what it generated before this existed, which is what keeps every checked-in
/// routing fixture and every existing application unchanged.
/// </para>
/// </remarks>
public class RegisteredRouteCatalogTests
{
    private static readonly Type[] Anchors = [typeof(GetAttribute), typeof(FromBodyAttribute)];

    private const string Registration = """
        public class TenantRoutes : IRouteRegistration {
            public ValueTask Register(IRouteRegistry routes, CancellationToken cancellationToken) {
                routes.Get("/acme/items/{id:int}", typeof(ItemController), nameof(ItemController.Item));

                return default;
            }
        }
        """;

    private static string Application(
        string extra,
        string moduleAttributes = "",
        string constraints = "",
        string entryPointBaseList = "",
        string entryPointBody = "{ }"
    ) =>
        $$"""
            using System;
            using System.Threading;
            using System.Threading.Tasks;
            using Hardened.Shared.Runtime.Attributes;
            using Hardened.Web.Runtime.Attributes;
            using Hardened.Web.Runtime.Routing;

            namespace TestApp;

            [HardenedModule]
            {{moduleAttributes}}
            public partial class TestApplication{{entryPointBaseList}}
            {{entryPointBody}}

            {{constraints}}

            public class ItemController {
                [Get("/items/{id:int}")]
                public string Item(int id) => id.ToString();
            }

            {{extra}}
            """;

    private static GeneratorResult Generate(
        string extra,
        string moduleAttributes = "",
        string constraints = "",
        string entryPointBaseList = "",
        string entryPointBody = "{ }"
    ) =>
        GeneratorTestHarness
            .Run(
                new Dictionary<string, string>
                {
                    ["Test.cs"] = Application(
                        extra,
                        moduleAttributes,
                        constraints,
                        entryPointBaseList,
                        entryPointBody
                    ),
                },
                new IIncrementalGenerator[] { new WebLibrarySourceGenerator() },
                Anchors
            )
            .AssertNoErrors();

    private static string Catalog(
        string extra,
        string moduleAttributes = "",
        string constraints = ""
    ) => Generate(extra, moduleAttributes, constraints).SourceContaining("RouteHandlers");

    [VerifyTest]
    public void AnApplicationThatRegistersNothingEmitsNoCatalog()
    {
        var result = Generate("");

        Assert.DoesNotContain(
            result.GeneratedSources.Keys,
            key => key.Contains("RouteHandlers", StringComparison.Ordinal)
        );
        Assert.DoesNotContain("RegisteredRouteHandlers", result.SourceContaining("Routing"));
    }

    [VerifyTest]
    public void DeclaringARegistrationEmitsTheCatalog()
    {
        var catalog = Catalog(Registration);

        Assert.Contains(
            "class RegisteredRouteHandlers : global::Hardened.Web.Runtime.Routing.IGeneratedRouteHandlerCatalog",
            catalog
        );
    }

    /// <remarks>
    /// The routing table's own dependency method, so the catalog is registered by the same call
    /// that registers the table rather than by a second one an application has to remember.
    /// </remarks>
    [VerifyTest]
    public void TheCatalogIsRegisteredWithTheRoutingTable()
    {
        var routing = Generate(Registration).SourceContaining("Routing");

        Assert.Contains(
            "AddSingleton<global::Hardened.Web.Runtime.Routing.IGeneratedRouteHandlerCatalog, TestApp.TestApplication.RegisteredRouteHandlers>()",
            routing
        );
    }

    /// <remarks>
    /// Implementing the interface is the whole declaration. Nothing puts an entry point in the
    /// container and a registration class would otherwise need <c>[SingletonService]</c>, so the
    /// registration is emitted rather than asked for.
    /// </remarks>
    [VerifyTest]
    public void EveryImplementerIsRegistered()
    {
        var routing = Generate(Registration).SourceContaining("Routing");

        Assert.Contains(
            "TryAddEnumerable(serviceCollection, global::Microsoft.Extensions.DependencyInjection.ServiceDescriptor.Singleton<global::Hardened.Web.Runtime.Routing.IRouteRegistration, global::TestApp.TenantRoutes>())",
            routing
        );
    }

    /// <remarks>
    /// The shape that needs no class of its own. The entry point is a module rather than a service,
    /// so a <c>Register</c> method written on one was a method nothing called.
    /// </remarks>
    [VerifyTest]
    public void AnEntryPointThatRegistersIsRegisteredToo()
    {
        var routing = Generate(
                "",
                moduleAttributes: "",
                entryPointBaseList: " : IRouteRegistration",
                entryPointBody: """
                {
                    public ValueTask Register(IRouteRegistry routes, CancellationToken cancellationToken) {
                        routes.Get("/acme/items/{id:int}", typeof(ItemController), nameof(ItemController.Item));

                        return default;
                    }
                }
                """
            )
            .SourceContaining("Routing");

        Assert.Contains("IRouteRegistration, global::TestApp.TestApplication>())", routing);
    }

    /// <remarks>
    /// An abstract base declaring the interface for its subclasses is an ordinary thing to write,
    /// and registering it would be a container failure at startup about a type nobody meant to
    /// register.
    /// </remarks>
    [VerifyTest]
    public void AnAbstractImplementerIsNotRegistered()
    {
        var routing = Generate(
                Registration
                    + """

                    public abstract class RoutesBase : IRouteRegistration {
                        public abstract ValueTask Register(IRouteRegistry routes, CancellationToken cancellationToken);
                    }
                    """
            )
            .SourceContaining("Routing");

        Assert.DoesNotContain("global::TestApp.RoutesBase>())", routing);
    }

    /// <remarks>
    /// The declared route, not the composed one. The registry reads it for its token names, and the
    /// base path contributes none.
    /// </remarks>
    [VerifyTest]
    public void TheCatalogCarriesTheHandlerItWasDeclaredWith()
    {
        var routing = Catalog(Registration);

        Assert.Contains("typeof(global::TestApp.ItemController), \"Item\", \"GET\"", routing);
        Assert.Contains("\"/items/{id:int}\"", routing);
        Assert.Contains(
            "static (serviceProvider, routePath) => new global::TestApp.Generated.",
            routing
        );
    }

    [VerifyTest]
    public void TheCatalogCarriesTheEntryPointsCaseRuleAndBasePath()
    {
        var routing = Catalog(Registration, "[CaseInsensitiveRoutes]\n[BasePath(\"/catalog\")]");

        Assert.Contains("public bool CaseInsensitiveRoutes => true;", routing);
        Assert.Contains("public string BasePath => \"/catalog\";", routing);
    }

    [VerifyTest]
    public void AnEntryPointWithNeitherSaysSo()
    {
        var routing = Catalog(Registration);

        Assert.Contains("public bool CaseInsensitiveRoutes => false;", routing);
        Assert.Contains("public string BasePath => \"\";", routing);
    }

    /// <remarks>
    /// A constraint still has to be known at compile time to be compiled in. This is the same
    /// static method the generated table calls directly, handed over as a delegate so a template
    /// that only exists at run time can name it.
    /// </remarks>
    [VerifyTest]
    public void TheCatalogCarriesTheDeclaredRouteConstraints()
    {
        var routing = Catalog(
            Registration,
            constraints: """
            public static class Codes {
                [RouteConstraint("code")]
                public static bool IsCode(ReadOnlySpan<char> value) => value.Length == 3;
            }
            """
        );

        Assert.Contains("{ \"code\", global::TestApp.Codes.IsCode }", routing);
    }

    [VerifyTest]
    public void AnApplicationDeclaringNoConstraintCarriesAnEmptyMap()
    {
        var routing = Catalog(Registration);

        Assert.Contains(
            "Dictionary<string, global::Hardened.Web.Runtime.Routing.RouteConstraintTest>()",
            routing
        );
    }

    /// <summary>
    /// A handler whose documentation carries a double quote. 0.36.0-rc1000 shipped with the
    /// catalog's escaper escaping the quote and leaving the backslash alone, so the quote the
    /// document had already escaped was written to C# as an escaped backslash followed by a live
    /// quote, which ended the literal. Any application declaring an IRouteRegistration stopped
    /// compiling, and the template's own TodoController.Remove comment was enough to do it.
    /// </summary>
    /// <remarks>
    /// On a controller the registration does not name, because the catalog carries every handler
    /// in the compilation rather than the registered ones.
    /// </remarks>
    [VerifyTest]
    public void ADocCommentWithAQuoteStillCompiles()
    {
        var catalog = Catalog(
            Registration
                + """

                public class NoteController {
                    /// <summary>Answers 204 rather than 200 with "null" in it.</summary>
                    [Get("/notes")]
                    public string Note() => "";
                }
                """
        );

        Assert.Contains("""\\\"null""", catalog);
    }

    /// <summary>
    /// The same escaper meeting a backslash, which compiled and served a document
    /// System.Text.Json refused to parse: the document escaped it to a pair, the literal wrote the
    /// pair through unchanged, and C# decoded it back to the single backslash the document had
    /// escaped in the first place.
    /// </summary>
    [VerifyTest]
    public void ABackslashInADocCommentIsEscapedIntoTheLiteral()
    {
        var catalog = Catalog(
            Registration
                + """

                public class LogController {
                    /// <summary>Written to C:\logs\app.txt.</summary>
                    [Get("/logs")]
                    public string Log() => "";
                }
                """
        );

        Assert.Contains("""C:\\\\logs""", catalog);
    }
}
