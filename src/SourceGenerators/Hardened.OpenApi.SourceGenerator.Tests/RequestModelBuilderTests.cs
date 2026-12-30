using CSharpAuthor;
using Hardened.Generation.Models;
using Hardened.SourceGenerator.Models.Request;
using Hardened.SourceGenerator.Shared;
using Xunit;

namespace Hardened.OpenApi.SourceGenerator.Tests;

public class RequestModelBuilderTests
{
    private static ServiceSpecModel CreatePetstoreSpec()
    {
        return new ServiceSpecModel
        {
            FileName = "petstore",
            Schemas = new List<SchemaModel>
            {
                new() { Name = "Pet", Kind = SchemaKind.Object },
                new() { Name = "CreatePetRequest", Kind = SchemaKind.Object },
                new() { Name = "Store", Kind = SchemaKind.Object },
            },
            Services = new List<ServiceModel>
            {
                new()
                {
                    Tag = "Pet",
                    Operations = new List<OperationModel>
                    {
                        new()
                        {
                            OperationId = "listPets",
                            Path = "/pets",
                            HttpMethod = "GET",
                            ResponseIsArray = true,
                            ResponseArrayItemsRef = "#/components/schemas/Pet",
                            Parameters = new List<ParameterModel>
                            {
                                new()
                                {
                                    Name = "limit",
                                    In = "query",
                                    IsRequired = false,
                                    Type = "integer",
                                    Format = "int32",
                                },
                            },
                        },
                        new()
                        {
                            OperationId = "createPet",
                            Path = "/pets",
                            HttpMethod = "POST",
                            RequestBodyRef = "#/components/schemas/CreatePetRequest",
                            ResponseRef = "#/components/schemas/Pet",
                        },
                        new()
                        {
                            OperationId = "getPet",
                            Path = "/pets/{petId}",
                            HttpMethod = "GET",
                            ResponseRef = "#/components/schemas/Pet",
                            Parameters = new List<ParameterModel>
                            {
                                new()
                                {
                                    Name = "petId",
                                    In = "path",
                                    IsRequired = true,
                                    Type = "string",
                                },
                            },
                        },
                        new()
                        {
                            OperationId = "deletePet",
                            Path = "/pets/{petId}",
                            HttpMethod = "DELETE",
                            SuccessStatusCode = 204,
                            Parameters = new List<ParameterModel>
                            {
                                new()
                                {
                                    Name = "petId",
                                    In = "path",
                                    IsRequired = true,
                                    Type = "string",
                                },
                            },
                        },
                    },
                },
                new()
                {
                    Tag = "Store",
                    Operations = new List<OperationModel>
                    {
                        new()
                        {
                            OperationId = "listStores",
                            Path = "/stores",
                            HttpMethod = "GET",
                            ResponseIsArray = true,
                            ResponseArrayItemsRef = "#/components/schemas/Store",
                        },
                    },
                },
            },
        };
    }

    [VerifyTest]
    public void BuildModels_PetstoreSpec_ProducesCorrectCountAndControllerTypes()
    {
        var spec = CreatePetstoreSpec();

        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        Assert.Equal(5, models.Count);

        // All Pet operations should map to IPetService
        var petModels = models.Where(m => m.ControllerType.Name == "IPetService").ToList();
        Assert.Equal(4, petModels.Count);

        // Store operation should map to IStoreService
        var storeModels = models.Where(m => m.ControllerType.Name == "IStoreService").ToList();
        Assert.Single(storeModels);
    }

    [VerifyTest]
    public void BuildModels_PetstoreSpec_HasCorrectMethodNamesAndPaths()
    {
        var spec = CreatePetstoreSpec();

        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        Assert.Contains(
            models,
            m => m.HandlerMethod == "ListPets" && m.Name.Path == "/pets" && m.Name.Method == "GET"
        );
        Assert.Contains(
            models,
            m => m.HandlerMethod == "CreatePet" && m.Name.Path == "/pets" && m.Name.Method == "POST"
        );
        Assert.Contains(
            models,
            m =>
                m.HandlerMethod == "GetPet"
                && m.Name.Path == "/pets/{petId}"
                && m.Name.Method == "GET"
        );
        Assert.Contains(
            models,
            m =>
                m.HandlerMethod == "DeletePet"
                && m.Name.Path == "/pets/{petId}"
                && m.Name.Method == "DELETE"
        );
        Assert.Contains(
            models,
            m =>
                m.HandlerMethod == "ListStores"
                && m.Name.Path == "/stores"
                && m.Name.Method == "GET"
        );
    }

    [VerifyTest]
    public void BuildModels_PathParameter_MapsToPathBindType()
    {
        var spec = CreatePetstoreSpec();

        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        var getPet = models.First(m => m.HandlerMethod == "GetPet");
        var petIdParam = getPet.RequestParameterInformationList.First(p => p.Name == "petId");

        Assert.Equal(ParameterBindType.Path, petIdParam.BindingType);
        Assert.True(petIdParam.Required);
        Assert.Equal("petId", petIdParam.BindingName);
    }

    [VerifyTest]
    public void BuildModels_QueryParameter_MapsToQueryStringBindType()
    {
        var spec = CreatePetstoreSpec();

        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        var listPets = models.First(m => m.HandlerMethod == "ListPets");
        var limitParam = listPets.RequestParameterInformationList.First(p => p.Name == "limit");

        Assert.Equal(ParameterBindType.QueryString, limitParam.BindingType);
        Assert.False(limitParam.Required);
    }

    [VerifyTest]
    public void BuildModels_RequestBody_MapsToBodyBindType()
    {
        var spec = CreatePetstoreSpec();

        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        var createPet = models.First(m => m.HandlerMethod == "CreatePet");
        var bodyParam = createPet.RequestParameterInformationList.First(p => p.Name == "body");

        Assert.Equal(ParameterBindType.Body, bodyParam.BindingType);
        Assert.True(bodyParam.Required);
    }

    [VerifyTest]
    public void BuildModels_RefResponse_HasTaskOfTReturnType()
    {
        var spec = CreatePetstoreSpec();

        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        var getPet = models.First(m => m.HandlerMethod == "GetPet");
        Assert.NotNull(getPet.ResponseInformation.ReturnType);
        Assert.True(getPet.ResponseInformation.IsAsync);
    }

    [VerifyTest]
    public void BuildModels_ArrayResponse_HasTaskOfListReturnType()
    {
        var spec = CreatePetstoreSpec();

        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        var listPets = models.First(m => m.HandlerMethod == "ListPets");
        Assert.NotNull(listPets.ResponseInformation.ReturnType);
        Assert.True(listPets.ResponseInformation.IsAsync);
    }

    [VerifyTest]
    public void BuildModels_VoidResponse_HasNullReturnType()
    {
        var spec = CreatePetstoreSpec();

        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        var deletePet = models.First(m => m.HandlerMethod == "DeletePet");
        Assert.Null(deletePet.ResponseInformation.ReturnType);
        Assert.True(deletePet.ResponseInformation.IsAsync);
    }

    private static RequestHandlerModel BuildFor(string? contentType) =>
        RequestModelBuilder
            .BuildModels(
                SpecReturning(contentType),
                "Test.Api.Models",
                "Test.Api.Services",
                "Test.Api.Generated",
                "Test.Api.Validation"
            )
            .Single();

    /// <summary>
    /// A text/html declaration does not force a raw content type. There is no raw path for a spec
    /// to opt an operation into, which is why the clear-it-when-templated workaround that used to
    /// exist in two places is gone.
    /// </summary>
    [VerifyTest]
    public void BuildModels_Html_DoesNotForceTheContentType()
    {
        Assert.True(
            string.IsNullOrEmpty(BuildFor("text/html").ResponseInformation.RawResponseContentType)
        );
    }

    // ── [Output<T>] on the implementation ─────────────────────────

    private static readonly ITypeDefinition FortunesView = TypeDefinition.Get(
        "Test.Views",
        "Fortunes"
    );

    private static RequestHandlerModel EnrichRobots(
        ITypeDefinition? outputType,
        params AttributeModel[] methodAttributes
    )
    {
        var models = RequestModelBuilder.BuildModels(
            SpecReturning("text/html"),
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        var handlerInfo = new HandlerInfo(
            TypeDefinition.Get("Test", "MetaServiceImpl"),
            TypeDefinition.Get("Test.Api.Services", "IMetaService"),
            new List<AttributeModel>(),
            new List<HandlerMethodFilterInfo>
            {
                new("Robots", methodAttributes.ToList(), outputType, implements: ["IMetaService"]),
            }
        );

        return RequestModelBuilder
            .EnrichWithHandlerFilters(models, new List<HandlerInfo> { handlerInfo })
            .Single();
    }

    /// <summary>
    /// The view is named on the implementation, by type. Which view renders a model is how the
    /// operation is fulfilled, not part of the contract it publishes - and a document has no way to
    /// name a type in the assembly that will implement it.
    /// </summary>
    [VerifyTest]
    public void EnrichWithHandlerFilters_OutputAttribute_SetsTheOutputType()
    {
        Assert.Equal(FortunesView, EnrichRobots(FortunesView).ResponseInformation.OutputType);
    }

    /// <summary>Other method attributes are still filters.</summary>
    [VerifyTest]
    public void EnrichWithHandlerFilters_OutputAttribute_LeavesOtherAttributesAsFilters()
    {
        var other = new AttributeModel(TypeDefinition.Get("Test", "AuditAttribute"), "", "");

        var model = EnrichRobots(FortunesView, other);

        Assert.Equal(FortunesView, model.ResponseInformation.OutputType);
        Assert.Equal(new[] { other }, model.Filters);
    }

    /// <summary>An implementation that names no view leaves the response untemplated.</summary>
    [VerifyTest]
    public void EnrichWithHandlerFilters_NoOutputAttribute_LeavesNoOutput()
    {
        Assert.Null(EnrichRobots(null).ResponseInformation.OutputType);
    }

    private static ServiceSpecModel SpecReturning(string? contentType) =>
        new()
        {
            FileName = "content",
            Services = new List<ServiceModel>
            {
                new()
                {
                    Tag = "Meta",
                    Operations = new List<OperationModel>
                    {
                        new()
                        {
                            OperationId = "robots",
                            Path = "/robots.txt",
                            HttpMethod = "GET",
                            ResponseContentType = contentType,
                            ResponseType = "string",
                        },
                    },
                },
            },
        };

    private static RequestHandlerModel BuildRobots(string? contentType) =>
        RequestModelBuilder
            .BuildModels(
                SpecReturning(contentType),
                "Test.Api.Models",
                "Test.Api.Services",
                "Test.Api.Generated",
                "Test.Api.Validation"
            )
            .Single();

    /// <summary>
    /// A spec-declared media type does not force the response's content type.
    /// </summary>
    /// <remarks>
    /// It used to: the media type became <c>RawResponseContentType</c>, which the generator emitted
    /// as a <c>DefaultOutput</c> closure, so a <c>text/plain</c> operation answered text/plain
    /// whatever the client asked for. That is the producer overruling the client, which is not what
    /// a content map means - it describes the representation available, and the client says which
    /// it wants. <c>/plaintext</c> still answers text/plain because the client asks for it, and a
    /// handler that genuinely must force one says so with <c>[RawResponse]</c>.
    ///
    /// What the spec's media type still decides is the return type: reading the text/plain schema is
    /// what makes the generated method <c>Task&lt;string&gt;</c> rather than bare <c>Task</c>, and
    /// without a return value there is nothing to negotiate over at all.
    /// </remarks>
    [VerifyTest]
    public void BuildModels_ANonJsonResponse_DoesNotForceTheContentType()
    {
        Assert.True(
            string.IsNullOrEmpty(
                BuildRobots("text/plain").ResponseInformation.RawResponseContentType
            )
        );
    }

    /// <summary>
    /// JSON does not take the raw path. The raw writer writes the response value straight to the
    /// body, which is right for a string and wrong for a model.
    /// </summary>
    [VerifyTest]
    public void BuildModels_JsonResponse_LeavesRawResponseContentTypeUnset()
    {
        Assert.True(
            string.IsNullOrEmpty(
                BuildRobots("application/json").ResponseInformation.RawResponseContentType
            )
        );
    }

    /// <summary>An operation declaring no response content stays on the JSON path.</summary>
    [VerifyTest]
    public void BuildModels_NoResponseContentType_LeavesRawResponseContentTypeUnset()
    {
        Assert.True(
            string.IsNullOrEmpty(BuildRobots(null).ResponseInformation.RawResponseContentType)
        );
    }

    /// <summary>
    /// A vendor JSON media type is still JSON. Matching on the substring rather than on equality is
    /// what keeps application/problem+json and application/vnd.api+json off the raw path.
    /// </summary>
    [VerifyTest]
    public void BuildModels_VendorJsonResponse_LeavesRawResponseContentTypeUnset()
    {
        Assert.True(
            string.IsNullOrEmpty(
                BuildRobots("application/problem+json").ResponseInformation.RawResponseContentType
            )
        );
    }

    [VerifyTest]
    [Row("IPetService", "PetController")]
    [Row("IService", "Controller")]
    [Row("PetHandler", "PetHandlerController")]
    [Row("IFoo", "FooController")]
    [Row("PetService", "PetController")]
    public void DeriveControllerName_VariousInputs_ProducesExpectedOutput(
        string interfaceName,
        string expected
    )
    {
        var result = RequestModelBuilder.DeriveControllerName(interfaceName);

        Assert.Equal(expected, result);
    }

    [VerifyTest]
    public void EnrichWithHandlerFilters_NoHandlerInfos_ReturnsModelsUnchanged()
    {
        var spec = CreatePetstoreSpec();
        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        var result = RequestModelBuilder.EnrichWithHandlerFilters(
            models,
            Array.Empty<HandlerInfo>()
        );

        Assert.Same(models, result);
    }

    [VerifyTest]
    public void EnrichWithHandlerFilters_ClassFilter_AppliedToAllMatchedHandlers()
    {
        var spec = CreatePetstoreSpec();
        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        var classFilter = new AttributeModel(
            TypeDefinition.Get("Test", "MyFilterAttribute"),
            "",
            ""
        );

        var handlerInfo = new HandlerInfo(
            TypeDefinition.Get("Test", "PetServiceImpl"),
            TypeDefinition.Get("Test.Api.Services", "IPetService"),
            new List<AttributeModel> { classFilter },
            new List<HandlerMethodFilterInfo>()
        );

        var result = RequestModelBuilder.EnrichWithHandlerFilters(
            models,
            new List<HandlerInfo> { handlerInfo }
        );

        // All Pet handlers should have the class filter
        var petModels = result.Where(m => m.ControllerType.Name == "IPetService").ToList();
        Assert.All(petModels, m => Assert.Contains(classFilter, m.Filters));

        // Store handler should not have the filter
        var storeModel = result.First(m => m.ControllerType.Name == "IStoreService");
        Assert.Empty(storeModel.Filters);
    }

    [VerifyTest]
    public void EnrichWithHandlerFilters_MethodFilter_AppliedOnlyToMatchingMethod()
    {
        var spec = CreatePetstoreSpec();
        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        var methodFilter = new AttributeModel(
            TypeDefinition.Get("Test", "AuthorizeAttribute"),
            "",
            ""
        );

        var handlerInfo = new HandlerInfo(
            TypeDefinition.Get("Test", "PetServiceImpl"),
            TypeDefinition.Get("Test.Api.Services", "IPetService"),
            new List<AttributeModel>(),
            new List<HandlerMethodFilterInfo>
            {
                new(
                    "CreatePet",
                    new List<AttributeModel> { methodFilter },
                    implements: ["IPetService"]
                ),
            }
        );

        var result = RequestModelBuilder.EnrichWithHandlerFilters(
            models,
            new List<HandlerInfo> { handlerInfo }
        );

        var createPet = result.First(m => m.HandlerMethod == "CreatePet");
        Assert.Contains(methodFilter, createPet.Filters);

        var listPets = result.First(m => m.HandlerMethod == "ListPets");
        Assert.Empty(listPets.Filters);
    }

    [VerifyTest]
    public void BuildModels_HeaderParameter_MapsToHeaderBindType()
    {
        var spec = new ServiceSpecModel
        {
            FileName = "test",
            Services = new List<ServiceModel>
            {
                new()
                {
                    Tag = "Auth",
                    Operations = new List<OperationModel>
                    {
                        new()
                        {
                            OperationId = "getProfile",
                            Path = "/profile",
                            HttpMethod = "GET",
                            Parameters = new List<ParameterModel>
                            {
                                new()
                                {
                                    Name = "Authorization",
                                    In = "header",
                                    IsRequired = true,
                                    Type = "string",
                                },
                            },
                        },
                    },
                },
            },
        };

        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Models",
            "Test.Services",
            "Test.Generated",
            "Test.Api.Validation"
        );

        var getProfile = models.First(m => m.HandlerMethod == "GetProfile");
        var authParam = getProfile.RequestParameterInformationList.First(p =>
            p.BindingName == "Authorization"
        );

        Assert.Equal(ParameterBindType.Header, authParam.BindingType);
    }

    /// <summary>
    /// The dispatch half of <c>$(HardenedBindCancellationToken)</c>: the argument the generated
    /// call passes, matching the parameter <c>ServiceInterfaceEmitter</c> put on the interface it
    /// calls through.
    /// </summary>
    /// <remarks>
    /// Bound the way a code-first handler's own <c>CancellationToken</c> parameter is, which is off
    /// the context at <c>FilterOrder.Serialization</c> - inside <c>TimeoutFilter</c>'s span, and so
    /// the budget's token rather than the transport's.
    /// </remarks>
    [VerifyTest]
    public void BuildModels_BindCancellationToken_AddsABoundTokenLast()
    {
        var spec = CreatePetstoreSpec();
        spec.BindCancellationToken = true;

        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        var createPet = models.First(m => m.HandlerMethod == "CreatePet");
        var parameters = createPet.RequestParameterInformationList;
        var token = parameters[parameters.Count - 1];

        Assert.Equal(ParameterBindType.CancellationToken, token.BindingType);
        Assert.Equal("cancellationToken", token.Name);
        Assert.Equal("CancellationToken", token.ParameterType.Name);

        // After the body, matching the signature. A transposed argument list still compiles when the
        // types happen to line up, so the position is what this pins.
        Assert.Equal(ParameterBindType.Body, parameters[parameters.Count - 2].BindingType);
    }

    [VerifyTest]
    public void BuildModels_WithoutTheFlag_BindsNoToken()
    {
        var spec = CreatePetstoreSpec();

        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        Assert.DoesNotContain(
            models.SelectMany(m => m.RequestParameterInformationList),
            p => p.BindingType == ParameterBindType.CancellationToken
        );
    }

    /// <summary>
    /// Every operation, because the flag is a whole-spec answer and the interface it has to match
    /// puts the parameter on every method.
    /// </summary>
    [VerifyTest]
    public void BuildModels_BindCancellationToken_ReachesEveryOperation()
    {
        var spec = CreatePetstoreSpec();
        spec.BindCancellationToken = true;

        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        Assert.All(
            models,
            model =>
                Assert.Contains(
                    model.RequestParameterInformationList,
                    p => p.BindingType == ParameterBindType.CancellationToken
                )
        );
    }

    /// <summary>
    /// A streamed operation binds it the same way. Its dispatch is wired to the async-enumerable
    /// filters rather than the standard ones, so the argument list is worth pinning separately.
    /// </summary>
    [VerifyTest]
    public void BuildModels_BindCancellationToken_ReachesAStreamedOperation()
    {
        var spec = CreatePetstoreSpec();
        spec.BindCancellationToken = true;
        spec.Schemas.Add(new SchemaModel { Name = "PetEvent", Kind = SchemaKind.Object });
        spec.Services[0]
            .Operations.Add(
                new OperationModel
                {
                    OperationId = "petEvents",
                    Path = "/pets/{petId}/events",
                    HttpMethod = "GET",
                    ItemSchemaRef = "#/components/schemas/PetEvent",
                    Parameters = new List<ParameterModel>
                    {
                        new()
                        {
                            Name = "petId",
                            In = "path",
                            IsRequired = true,
                            Type = "string",
                        },
                    },
                }
            );

        var models = RequestModelBuilder.BuildModels(
            spec,
            "Test.Api.Models",
            "Test.Api.Services",
            "Test.Api.Generated",
            "Test.Api.Validation"
        );

        var events = models.First(m => m.HandlerMethod == "PetEvents");
        var parameters = events.RequestParameterInformationList;

        Assert.Equal(
            ParameterBindType.CancellationToken,
            parameters[parameters.Count - 1].BindingType
        );
    }
}
