using System.Text.Json;
using System.Text.RegularExpressions;
using Hardened.SourceGeneration.Testing;
using Xunit;

namespace Hardened.OpenApi.SourceGenerator.Tests;

/// <summary>
/// What is written on any declaration of a <c>partial</c> <c>[Handler]</c> class reaches the
/// operations it implements.
/// </summary>
/// <remarks>
/// <c>[Handler]</c> is in <c>Test.cs</c>. The other declaration is in a second file whose name
/// sorts before it or after it, because declarations are ordered by file name and neither order may
/// lose anything.
/// </remarks>
public class PartialHandlerTests
{
    private const string Before = "PetServiceImpl.cs";

    private const string After = "ZPetServiceImpl.cs";

    private const string Spec = """
        openapi: "3.0.0"
        info: { title: Pets, version: "1.0" }
        paths:
          /pets:
            get:
              tags: [Pet]
              operationId: listPets
              responses:
                '200':
                  description: The pets
                  content:
                    application/json:
                      schema: { type: string }
          /pets/oldest:
            get:
              tags: [Pet]
              operationId: oldestPet
              responses:
                '200':
                  description: The oldest pet
                  content:
                    application/json:
                      schema: { type: string }
        """;

    private const string ListPets = """
        public Task<string> ListPets() => Task.FromResult("all");
        """;

    private const string OldestPet = """
        public Task<string> OldestPet() => Task.FromResult("oldest");
        """;

    /// <summary>
    /// <c>Names</c> is in a namespace that only the declaration without <c>[Handler]</c> imports,
    /// so an argument naming it binds in that file and nowhere else.
    /// </summary>
    private const string Shared = """
        using Hardened.Requests.Abstract.Execution;
        using Hardened.Requests.Abstract.Outputs;

        namespace TestNamespace.Constants {
            public static class Names {
                public const string Grant = "pets:read";
            }
        }

        namespace TestNamespace.Views {
            public class PetView : IHardenedResponseOutput<string> {
                public string ContentType => "text/html";

                public Task WriteOutput(IExecutionContext context) => Task.CompletedTask;
            }
        }

        namespace TestNamespace {
            [AttributeUsage(AttributeTargets.All)]
            public class AuditAttribute : Attribute {
                public AuditAttribute(string name = "") { }
            }

            [AttributeUsage(AttributeTargets.All)]
            public class OutputAttribute<T> : Attribute { }

            public abstract class HandlerBase { }

            public interface IOther { }
        }
        """;

    private static string Other(string declaration, string usings = "") =>
        $$"""
            using Hardened.Requests.Abstract.Responses;
            using Hardened.Requests.Runtime.Authorization;
            using Hardened.Requests.Runtime.RateLimiting;
            using Hardened.Web.Runtime.Responses;
            using TestNamespace.Constants;
            using TestNamespace.Services;
            {{usings}}

            namespace TestNamespace;

            {{declaration}}
            """;

    private static GeneratorResult Generate(
        string fileName,
        string handler,
        string other,
        string usings = ""
    ) =>
        OpenApiGenerator.Run(
            Spec,
            OpenApiGenerator.EntryPointWithHandler(handler),
            additionalSources: new Dictionary<string, string>
            {
                ["Shared.cs"] = Shared,
                [fileName] = Other(other, usings),
            }
        );

    /// <summary>
    /// <c>OldestPet</c>, with <paramref name="attributes"/> on it, in the file without
    /// <c>[Handler]</c>.
    /// </summary>
    private static GeneratorResult GenerateWithMethod(string fileName, string attributes) =>
        Generate(
                fileName,
                $$"""
                [Handler]
                public partial class PetServiceImpl : IPetService {
                    {{ListPets}}
                }
                """,
                $$"""
                public partial class PetServiceImpl {
                    {{attributes}}
                    {{OldestPet}}
                }
                """
            )
            .AssertNoErrors();

    /// <summary><paramref name="attributes"/> on the declaration without <c>[Handler]</c>.</summary>
    private static GeneratorResult GenerateWithClass(string fileName, string attributes) =>
        Generate(
                fileName,
                $$"""
                [Handler]
                public partial class PetServiceImpl : IPetService {
                    {{ListPets}}
                    {{OldestPet}}
                }
                """,
                $$"""
                {{attributes}}
                public partial class PetServiceImpl { }
                """
            )
            .AssertNoErrors();

    private static string Metadata(GeneratorResult result, string handler)
    {
        var match = Regex.Match(
            result.SourceContaining("PetController_" + handler),
            @"_metadata\s*=\s*new object\[\]\s*\{(.*?)\};",
            RegexOptions.Singleline
        );

        return match.Success ? match.Groups[1].Value : "";
    }

    private static JsonElement Operation(GeneratorResult result, string path) =>
        SpecFirstDocumentTests
            .PublishedDocumentFrom(result)
            .GetProperty("paths")
            .GetProperty(path)
            .GetProperty("get");

    private static string[] Statuses(JsonElement operation) =>
        operation
            .GetProperty("responses")
            .EnumerateObject()
            .Select(response => response.Name)
            .OrderBy(status => status, StringComparer.Ordinal)
            .ToArray();

    private static void AssertRegistered(GeneratorResult result)
    {
        Assert.Contains(
            "AddTransient<global::TestNamespace.Services.IPetService, "
                + "global::TestNamespace.PetServiceImpl>()",
            string.Join("\n", result.GeneratedSources.Values)
        );
        Assert.DoesNotContain(
            result.GeneratorDiagnostics,
            diagnostic =>
                diagnostic.Id
                    is HandlerBindingDiagnostics.NoHandlerId
                        or HandlerBindingDiagnostics.NoServiceInterfaceId
        );
    }

    #region methods

    [VerifyTest]
    [Row(Before)]
    [Row(After)]
    public void AMethodAttributeInTheOtherFileReachesItsRoute(string fileName)
    {
        var result = GenerateWithMethod(fileName, "[Audit(Names.Grant)]");

        Assert.Contains(
            "AuditAttribute(global::TestNamespace.Constants.Names.Grant)",
            Metadata(result, "OldestPet")
        );
        Assert.DoesNotContain("AuditAttribute", Metadata(result, "ListPets"));
    }

    [VerifyTest]
    [Row(Before)]
    [Row(After)]
    public void AMethodFilterInTheOtherFileReachesItsRouteAndItsDocument(string fileName)
    {
        var result = GenerateWithMethod(fileName, "[RateLimit(PermitLimit = 2)]");

        Assert.Contains("RateLimitAttribute", Metadata(result, "OldestPet"));
        Assert.Equal(["200", "429"], Statuses(Operation(result, "/pets/oldest")));
        Assert.Equal(["200"], Statuses(Operation(result, "/pets")));
    }

    [VerifyTest]
    [Row(Before)]
    [Row(After)]
    public void AMethodAuthorizationAttributeInTheOtherFileGuardsItsRoute(string fileName)
    {
        var result = GenerateWithMethod(fileName, "[AuthorizeGrants(Names.Grant)]");

        Assert.Contains(
            "AuthorizeGrantsAttribute(global::TestNamespace.Constants.Names.Grant)",
            Metadata(result, "OldestPet")
        );
        Assert.Contains("403", Statuses(Operation(result, "/pets/oldest")));
        Assert.DoesNotContain("AuthorizeGrants", Metadata(result, "ListPets"));
    }

    /// <summary>
    /// These two are read off the method's symbol rather than its syntax, so they need the other
    /// file's model for a different reason.
    /// </summary>
    [VerifyTest]
    public void HeadersDeclaredOnAMethodInTheOtherFileReachTheDocument()
    {
        var operation = Operation(
            GenerateWithMethod(
                Before,
                """
                [AnswersHeader(200, "X-Pet-Source")]
                [ReadsHeader("X-Pet-Region")]
                """
            ),
            "/pets/oldest"
        );

        Assert.True(
            operation
                .GetProperty("responses")
                .GetProperty("200")
                .GetProperty("headers")
                .TryGetProperty("X-Pet-Source", out _)
        );
        Assert.Contains(
            operation.GetProperty("parameters").EnumerateArray(),
            parameter => parameter.GetProperty("name").GetString() == "X-Pet-Region"
        );
    }

    [VerifyTest]
    [Row(Before)]
    [Row(After)]
    public void AnOutputInTheOtherFileWritesItsRoutesResponse(string fileName)
    {
        var result = GenerateWithMethod(fileName, "[Output<Views.PetView>]");

        Assert.Contains(
            "new global::TestNamespace.Views.PetView()",
            result.SourceContaining("PetController_OldestPet")
        );
        Assert.DoesNotContain("PetView", result.SourceContaining("PetController_ListPets"));
    }

    /// <summary>
    /// A partial method is one method, so what either of its declarations carries applies to it.
    /// </summary>
    [VerifyTest]
    [Row(Before)]
    [Row(After)]
    public void BothDeclarationsOfAPartialMethodAreRead(string fileName)
    {
        var result = Generate(
                fileName,
                $$"""
                [Handler]
                public partial class PetServiceImpl : IPetService {
                    {{ListPets}}

                    [Audit]
                    public partial Task<string> OldestPet() => Task.FromResult("oldest");
                }
                """,
                """
                public partial class PetServiceImpl {
                    [AuthorizeGrants("pets:read")]
                    public partial Task<string> OldestPet();
                }
                """
            )
            .AssertNoErrors();

        Assert.Contains("AuditAttribute", Metadata(result, "OldestPet"));
        Assert.Contains("AuthorizeGrantsAttribute", Metadata(result, "OldestPet"));
        Assert.Contains("403", Statuses(Operation(result, "/pets/oldest")));
    }

    /// <summary>
    /// <c>[AllowAnonymous]</c> cancels a requirement wherever each is written.
    /// </summary>
    [VerifyTest]
    public void AllowAnonymousOnOneDeclarationOfAPartialMethodCancelsTheOthersRequirement()
    {
        var result = Generate(
                Before,
                $$"""
                [Handler]
                public partial class PetServiceImpl : IPetService {
                    {{ListPets}}

                    [Hardened.Requests.Runtime.Authorization.AuthorizeGrants("pets:read")]
                    public partial Task<string> OldestPet() => Task.FromResult("oldest");
                }
                """,
                """
                public partial class PetServiceImpl {
                    [AllowAnonymous]
                    public partial Task<string> OldestPet();
                }
                """
            )
            .AssertNoErrors();

        Assert.Equal(["200"], Statuses(Operation(result, "/pets/oldest")));
    }

    /// <summary>
    /// An operation takes what is on the method that implements it. An overload has the same name
    /// and implements nothing, so it must not stand in for that method from either file.
    /// </summary>
    [VerifyTest]
    [Row(Before, "[Audit]")]
    [Row(After, "[Audit]")]
    [Row(Before, "")]
    [Row(After, "")]
    public void AnOverloadBesideHandlerDoesNotHideTheMethodInTheOtherFile(
        string fileName,
        string overloadAttributes
    )
    {
        var result = Generate(
                fileName,
                $$"""
                [Handler]
                [Hardened.Requests.Runtime.RateLimiting.RateLimit(PermitLimit = 2)]
                public partial class PetServiceImpl : IPetService {
                    {{ListPets}}

                    {{overloadAttributes}}
                    private string OldestPet(int skip) => "";
                }
                """,
                $$"""
                public partial class PetServiceImpl {
                    [AuthorizeGrants("pets:read")]
                    {{OldestPet}}
                }
                """
            )
            .AssertNoErrors();

        AssertOnlyTheGuard(result);
    }

    [VerifyTest]
    [Row(Before, "[Audit]")]
    [Row(After, "[Audit]")]
    [Row(Before, "")]
    [Row(After, "")]
    public void AnOverloadInTheOtherFileDoesNotHideTheMethodBesideHandler(
        string fileName,
        string overloadAttributes
    )
    {
        var result = Generate(
                fileName,
                $$"""
                [Handler]
                public partial class PetServiceImpl : IPetService {
                    {{ListPets}}

                    [Hardened.Requests.Runtime.Authorization.AuthorizeGrants("pets:read")]
                    {{OldestPet}}
                }
                """,
                $$"""
                [RateLimit(PermitLimit = 2)]
                public partial class PetServiceImpl {
                    {{overloadAttributes}}
                    private string OldestPet(int skip) => "";
                }
                """
            )
            .AssertNoErrors();

        AssertOnlyTheGuard(result);
    }

    /// <summary>A public overload is one that only the interface can tell apart.</summary>
    [VerifyTest]
    public void APublicOverloadInOneFileDoesNotHideTheOperationsMethod()
    {
        var result = Generate(
                After,
                $$"""
                [Handler]
                [Hardened.Requests.Runtime.RateLimiting.RateLimit(PermitLimit = 2)]
                public partial class PetServiceImpl : IPetService {
                    {{ListPets}}

                    [Audit]
                    public string OldestPet(int skip) => "";

                    [Hardened.Requests.Runtime.Authorization.AuthorizeGrants("pets:read")]
                    {{OldestPet}}
                }
                """,
                "public partial class PetServiceImpl { }"
            )
            .AssertNoErrors();

        AssertOnlyTheGuard(result);
    }

    /// <summary>
    /// The public method has the operation's signature too, and the explicit one is what the
    /// interface calls.
    /// </summary>
    [VerifyTest]
    [Row(Before)]
    [Row(After)]
    public void AnExplicitImplementationInTheOtherFileIsTheOperationsMethod(string fileName)
    {
        var result = Generate(
                fileName,
                $$"""
                [Handler]
                [Hardened.Requests.Runtime.RateLimiting.RateLimit(PermitLimit = 2)]
                public partial class PetServiceImpl : IPetService {
                    {{ListPets}}

                    [Audit]
                    {{OldestPet}}
                }
                """,
                """
                public partial class PetServiceImpl {
                    [AuthorizeGrants("pets:read")]
                    Task<string> IPetService.OldestPet() => Task.FromResult("oldest");
                }
                """
            )
            .AssertNoErrors();

        AssertOnlyTheGuard(result);
    }

    /// <summary>
    /// With the interface unresolved there is no member to ask about. A method that is not public
    /// cannot implement one, and a public overload differs in its number of parameters.
    /// </summary>
    [VerifyTest]
    [Row(Before, "private")]
    [Row(After, "private")]
    [Row(Before, "public")]
    [Row(After, "public")]
    public void AnOverloadDoesNotHideTheMethodOfAnUnresolvedInterface(
        string fileName,
        string accessibility
    )
    {
        var result = OpenApiGenerator.Run(
            Spec,
            """
            using Hardened.Requests.Abstract.Attributes;
            using Hardened.Shared.Runtime.Attributes;

            namespace TestNamespace;

            [HardenedModule]
            public partial class TestApp { }

            [Handler]
            [Hardened.Requests.Runtime.RateLimiting.RateLimit(PermitLimit = 2)]
            public partial class PetServiceImpl : IPetService {
                [Audit]
                ACCESSIBILITY string OldestPet(int skip) => "";
            }
            """.Replace("ACCESSIBILITY", accessibility),
            additionalSources: new Dictionary<string, string>
            {
                ["Shared.cs"] = Shared,
                [fileName] = $$"""
                namespace TestNamespace;

                public partial class PetServiceImpl {
                    {{ListPets}}

                    [Hardened.Requests.Runtime.Authorization.AuthorizeGrants("pets:read")]
                    {{OldestPet}}
                }
                """,
            }
        );

        Assert.Contains(result.CompilationDiagnostics, diagnostic => diagnostic.Id == "CS0246");
        Assert.Empty(result.GeneratorExceptions);
        AssertOnlyTheGuard(result);
    }

    /// <summary>
    /// <c>OldestPet</c> has its own guard and the class's limit, and nothing from an overload.
    /// </summary>
    private static void AssertOnlyTheGuard(GeneratorResult result)
    {
        var metadata = Metadata(result, "OldestPet");

        Assert.Contains("AuthorizeGrantsAttribute", metadata);
        Assert.Contains("RateLimitAttribute", metadata);
        Assert.DoesNotContain("AuditAttribute", metadata);
        Assert.Equal(["200", "403", "429"], Statuses(Operation(result, "/pets/oldest")));
    }

    #endregion

    #region the class

    [VerifyTest]
    [Row(Before)]
    [Row(After)]
    public void AClassAttributeOnTheOtherDeclarationReachesEveryRoute(string fileName)
    {
        var result = GenerateWithClass(fileName, "[Audit(Names.Grant)]");

        foreach (var handler in new[] { "ListPets", "OldestPet" })
        {
            Assert.Contains(
                "AuditAttribute(global::TestNamespace.Constants.Names.Grant)",
                Metadata(result, handler)
            );
        }
    }

    [VerifyTest]
    [Row(Before)]
    [Row(After)]
    public void AClassAuthorizationAttributeOnTheOtherDeclarationGuardsEveryRoute(string fileName)
    {
        var result = GenerateWithClass(fileName, "[AuthorizeGrants(Names.Grant)]");

        foreach (var handler in new[] { "ListPets", "OldestPet" })
        {
            Assert.Contains("AuthorizeGrantsAttribute", Metadata(result, handler));
        }

        Assert.Contains("403", Statuses(Operation(result, "/pets")));
        Assert.Contains("403", Statuses(Operation(result, "/pets/oldest")));
    }

    /// <summary>A class attribute beside <c>[Handler]</c> covers a method in the other file.</summary>
    [VerifyTest]
    public void AClassAttributeBesideHandlerReachesTheRouteInTheOtherFile()
    {
        var result = Generate(
                Before,
                $$"""
                [Handler]
                [Hardened.Requests.Runtime.Authorization.AuthorizeGrants("pets:read")]
                public partial class PetServiceImpl : IPetService {
                    {{ListPets}}
                }
                """,
                $$"""
                public partial class PetServiceImpl {
                    {{OldestPet}}
                }
                """
            )
            .AssertNoErrors();

        Assert.Contains("AuthorizeGrantsAttribute", Metadata(result, "OldestPet"));
        Assert.Contains("403", Statuses(Operation(result, "/pets/oldest")));
    }

    #endregion

    #region the base list

    [VerifyTest]
    [Row(Before)]
    [Row(After)]
    public void AServiceInterfaceNamedOnTheOtherDeclarationIsRegistered(string fileName)
    {
        var result = Generate(
                fileName,
                $$"""
                [Handler]
                public partial class PetServiceImpl {
                    {{ListPets}}
                    {{OldestPet}}
                }
                """,
                "[Audit]\npublic partial class PetServiceImpl : IPetService { }"
            )
            .AssertNoErrors();

        AssertRegistered(result);
        Assert.Contains("AuditAttribute", Metadata(result, "ListPets"));
    }

    [VerifyTest]
    [Row(Before)]
    [Row(After)]
    public void AServiceInterfaceIsFoundWhenEachDeclarationNamesABaseType(string fileName)
    {
        var result = Generate(
                fileName,
                $$"""
                [Handler]
                public partial class PetServiceImpl : HandlerBase, IOther {
                    {{ListPets}}
                    {{OldestPet}}
                }
                """,
                "public partial class PetServiceImpl : IPetService { }"
            )
            .AssertNoErrors();

        AssertRegistered(result);
    }

    /// <summary>
    /// The interface can be another generator's output, which this pass cannot resolve. The name
    /// is then taken as written. Here it does not resolve because the file imports nothing.
    /// </summary>
    [VerifyTest]
    public void AnUnresolvedServiceInterfaceOnTheOtherDeclarationIsReadFromSyntax()
    {
        var result = OpenApiGenerator.Run(
            Spec,
            OpenApiGenerator.EntryPointWithHandler(
                $$"""
                [Handler]
                public partial class PetServiceImpl {
                    {{ListPets}}
                    {{OldestPet}}
                }
                """
            ),
            additionalSources: new Dictionary<string, string>
            {
                [Before] = """
                namespace TestNamespace;

                public partial class PetServiceImpl : IPetService { }
                """,
            }
        );

        Assert.Empty(result.GeneratorExceptions);
        AssertRegistered(result);
    }

    /// <summary>A handler that names no service on any declaration is still not one.</summary>
    [VerifyTest]
    public void AHandlerWithNoBaseListOnAnyDeclarationIsNotRegistered()
    {
        var result = Generate(
                Before,
                "[Handler]\npublic partial class PetServiceImpl { }",
                "public partial class PetServiceImpl { }"
            )
            .AssertNoErrors();

        Assert.Contains(
            result.GeneratorDiagnostics,
            diagnostic => diagnostic.Id == HandlerBindingDiagnostics.NoHandlerId
        );
    }

    #endregion
}
