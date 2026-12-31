using System.Linq;
using System.Text.Json;
using CSharpAuthor;
using Hardened.Generation.Models;
using Hardened.SourceGenerator.Models.Request;
using Hardened.SourceGenerator.OpenApiDocument;
using Hardened.SourceGenerator.Requests;
using Hardened.SourceGenerator.Shared;
using Hardened.Web.Runtime.Responses;
using Xunit;

namespace Hardened.SourceGenerator.Tests.OpenApiDocument;

/// <summary>
/// The document writer over the model shapes only a described front end supplies, driven
/// directly.
/// </summary>
/// <remarks>
/// <para>
/// This file is compiled into both this suite and <c>Hardened.Web.SourceGenerator.Tests</c>, the
/// way the SpecBridge tests are, because each generator wrapper compiles its own copy of the
/// writer and a test in one assembly covers that assembly's copy and nothing else. The emission
/// tests beside this file drive the writer through real source, which reaches only what
/// code-first can declare; the declared-facts branches - SpecParameter facets, security, headers,
/// the identity - exist in every copy and are otherwise exercised only by the IDL suite's.
/// </para>
/// </remarks>
public class DocumentWriterTests
{
    private static ITypeDefinition Type(string name) => TypeDefinition.Get("TestApp", name);

    private static EntryPointSelector.Model EntryPoint() =>
        new()
        {
            EntryPointType = Type("Application"),
            AttributeModels = System.Array.Empty<AttributeModel>(),
        };

    private static HandlerSchema Schema(string name) =>
        new(
            $"{{\"$ref\":\"#/components/schemas/{name}\"}}",
            new[] { new SchemaComponent(name, "{\"type\":\"object\"}") }
        );

    private static RequestHandlerModel Handler(
        RequestParameterInformation? parameter = null,
        IReadOnlyList<ResponseSchemaModel>? responses = null,
        IReadOnlyList<string>? security = null,
        string path = "/todos/{id}"
    ) =>
        new(
            new RequestHandlerNameModel(path, "GET"),
            Type("TodoController"),
            "GetTodo",
            TypeDefinition.Get("TestApp.Generated", "TodoController_GetTodo"),
            parameter == null ? [] : [parameter],
            new ResponseInformationModel { ReturnType = Type("Todo") },
            []
        )
        {
            ResponseSchema = Schema("Todo"),
            ResponseSchemas = responses ?? System.Array.Empty<ResponseSchemaModel>(),
            SecurityRequirements = security ?? System.Array.Empty<string>(),
        };

    /// <summary>
    /// Whole events below 3.2, where the array of them under <c>schema</c> is all that describes
    /// the stream.
    /// </summary>
    [VerifyTest]
    [Row(OpenApiVersion.V3_1, false)]
    [Row(OpenApiVersion.V3_2, true)]
    public void AStreamOfWholeEventsHasItsItemsAtEveryVersion(
        OpenApiVersion version,
        bool itemSchema
    )
    {
        var handler = Handler(path: "/todos/changes")
            .WithFilters(
                [],
                new ResponseInformationModel
                {
                    ReturnType = Type("ChangesEvent"),
                    IsAsyncEnumerable = true,
                    StreamFraming = StreamFramingNames.ServerSentEvents,
                },
                []
            );

        handler.ResponseSchema = SpecSchemaWriter.ForRef(
            "#/components/schemas/ChangesEvent",
            [
                new SchemaModel
                {
                    Name = "ChangesEvent",
                    Kind = SchemaKind.OneOf,
                    BranchesAreEvents = true,
                    OneOf =
                    {
                        new ChoiceBranchModel { Ref = "#/components/schemas/Todo", Name = "added" },
                    },
                },
                new SchemaModel { Name = "Todo", Kind = SchemaKind.Object },
            ]
        );

        var stream = Write(handler, version)
            .GetProperty("paths")
            .GetProperty("/todos/changes")
            .GetProperty("get")
            .GetProperty("responses")
            .GetProperty("200")
            .GetProperty("content")
            .GetProperty("text/event-stream");
        var item = stream.GetProperty("schema").GetProperty("items").GetProperty("properties");

        Assert.Equal("added", item.GetProperty("event").GetProperty("const").GetString());
        Assert.Equal(
            "#/components/schemas/Todo",
            item.GetProperty("data").GetProperty("contentSchema").GetProperty("$ref").GetString()
        );
        Assert.Equal(itemSchema, stream.TryGetProperty("itemSchema", out _));
    }

    private static JsonElement Write(
        RequestHandlerModel handler,
        OpenApiVersion version = OpenApiVersionFacts.Default,
        DocumentIdentity? identity = null
    ) =>
        JsonDocument
            .Parse(OpenApiDocumentGenerator.Write(EntryPoint(), [handler], "", version, identity))
            .RootElement;

    /// <summary>The same, over an entry point carrying <c>[Server]</c> arguments as source text.</summary>
    private static JsonElement WriteWithServerAttribute(
        string arguments,
        DocumentIdentity? identity = null
    )
    {
        var appModel = new EntryPointSelector.Model
        {
            EntryPointType = Type("Application"),
            AttributeModels = [new AttributeModel(Type("ServerAttribute"), arguments, "")],
        };

        return JsonDocument
            .Parse(
                OpenApiDocumentGenerator.Write(
                    appModel,
                    [Handler()],
                    "",
                    OpenApiVersionFacts.Default,
                    identity
                )
            )
            .RootElement;
    }

    private static (string Url, string? Description)[] Servers(JsonElement document) =>
        document
            .GetProperty("servers")
            .EnumerateArray()
            .Select(server =>
                (
                    server.GetProperty("url").GetString()!,
                    server.TryGetProperty("description", out var description)
                        ? description.GetString()
                        : null
                )
            )
            .ToArray();

    private static JsonElement LimitSchema(JsonElement document)
    {
        foreach (
            var parameter in document
                .GetProperty("paths")
                .GetProperty("/todos/{id}")
                .GetProperty("get")
                .GetProperty("parameters")
                .EnumerateArray()
        )
        {
            if (parameter.GetProperty("name").GetString() == "limit")
            {
                return parameter.GetProperty("schema");
            }
        }

        throw new Xunit.Sdk.XunitException("No limit parameter in the document.");
    }

    private static RequestParameterInformation Bound(ParameterModel spec) =>
        new(
            TypeDefinition.Get("System", "String"),
            "limit",
            false,
            null,
            ParameterBindType.QueryString,
            "limit",
            0
        )
        {
            SpecParameter = spec,
        };

    #region declared parameter facts

    [VerifyTest]
    public void TheDeclaredFacetsWinOverTheCSharpType()
    {
        var schema = LimitSchema(
            Write(
                Handler(
                    Bound(
                        new ParameterModel
                        {
                            Name = "limit",
                            In = "query",
                            Type = "integer",
                            Format = "int32",
                            Minimum = 1,
                            Maximum = 100,
                            Default = "20",
                            MinLength = 1,
                            MaxLength = 10,
                            Pattern = "^[0-9]+$",
                        }
                    )
                )
            )
        );

        Assert.Equal("integer", schema.GetProperty("type").GetString());
        Assert.Equal(1, schema.GetProperty("minimum").GetDecimal());
        Assert.Equal(100, schema.GetProperty("maximum").GetDecimal());
        Assert.Equal(20, schema.GetProperty("default").GetDecimal());
        Assert.Equal("^[0-9]+$", schema.GetProperty("pattern").GetString());
    }

    [VerifyTest]
    public void ExclusiveBoundsSpellPerVersion()
    {
        var spec = new ParameterModel
        {
            Name = "limit",
            In = "query",
            Type = "number",
            Minimum = 0,
            ExclusiveMinimum = true,
            Maximum = 1,
            ExclusiveMaximum = true,
        };

        var modern = LimitSchema(Write(Handler(Bound(spec))));

        Assert.Equal(0, modern.GetProperty("exclusiveMinimum").GetDecimal());
        Assert.Equal(1, modern.GetProperty("exclusiveMaximum").GetDecimal());

        var legacy = LimitSchema(Write(Handler(Bound(spec)), OpenApiVersion.V3_0));

        Assert.Equal(0, legacy.GetProperty("minimum").GetDecimal());
        Assert.True(legacy.GetProperty("exclusiveMinimum").GetBoolean());
        Assert.True(legacy.GetProperty("exclusiveMaximum").GetBoolean());
    }

    [VerifyTest]
    public void ADeclaredArrayKeepsItsItemAndBounds()
    {
        var schema = LimitSchema(
            Write(
                Handler(
                    Bound(
                        new ParameterModel
                        {
                            Name = "limit",
                            In = "query",
                            IsArray = true,
                            ArrayItemsType = "string",
                            MinItems = 1,
                            MaxItems = 5,
                        }
                    )
                )
            )
        );

        Assert.Equal("array", schema.GetProperty("type").GetString());
        Assert.Equal("string", schema.GetProperty("items").GetProperty("type").GetString());
        Assert.Equal(1, schema.GetProperty("minItems").GetInt32());
        Assert.Equal(5, schema.GetProperty("maxItems").GetInt32());
    }

    /// <summary>The non-numeric default spellings: booleans stay bare, prose stays quoted.</summary>
    [VerifyTest]
    public void DefaultsAreTypedByTheirSchema()
    {
        var flag = LimitSchema(
            Write(
                Handler(
                    Bound(
                        new ParameterModel
                        {
                            Name = "limit",
                            In = "query",
                            Type = "boolean",
                            Default = "true",
                        }
                    )
                )
            )
        );

        Assert.True(flag.GetProperty("default").GetBoolean());

        var text = LimitSchema(
            Write(
                Handler(
                    Bound(
                        new ParameterModel
                        {
                            Name = "limit",
                            In = "query",
                            Type = "string",
                            Default = "compact",
                        }
                    )
                )
            )
        );

        Assert.Equal("compact", text.GetProperty("default").GetString());

        // A default that does not parse as its declared type is a string rather than an invalid
        // document.
        var odd = LimitSchema(
            Write(
                Handler(
                    Bound(
                        new ParameterModel
                        {
                            Name = "limit",
                            In = "query",
                            Type = "integer",
                            Default = "lots",
                        }
                    )
                )
            )
        );

        Assert.Equal("lots", odd.GetProperty("default").GetString());
    }

    #endregion

    #region identity, security, headers, validation

    [VerifyTest]
    public void TheIdentityIsWrittenAndTheSchemesDeclared()
    {
        var document = Write(
            Handler(security: ["{\"BearerAuth\":[]}"]),
            identity: new DocumentIdentity(
                "Todos API",
                "2.0.0",
                "The todos.",
                [("BearerAuth", "{\"type\":\"http\",\"scheme\":\"bearer\"}")]
            )
        );

        var info = document.GetProperty("info");

        Assert.Equal("Todos API", info.GetProperty("title").GetString());
        Assert.Equal("2.0.0", info.GetProperty("version").GetString());
        Assert.Equal("The todos.", info.GetProperty("description").GetString());

        Assert.Equal(
            "bearer",
            document
                .GetProperty("components")
                .GetProperty("securitySchemes")
                .GetProperty("BearerAuth")
                .GetProperty("scheme")
                .GetString()
        );

        var operation = document.GetProperty("paths").GetProperty("/todos/{id}").GetProperty("get");
        var requirement = Assert.Single(operation.GetProperty("security").EnumerateArray());

        Assert.Equal(0, requirement.GetProperty("BearerAuth").GetArrayLength());
    }

    /// <summary>
    /// A contract's own <c>servers</c>, which used to be read for a base path and dropped.
    /// </summary>
    /// <remarks>
    /// Where the application is served is the one thing a document cannot derive from the code, so
    /// dropping it left a generated client with every path and no host to send one to.
    /// </remarks>
    [VerifyTest]
    public void TheContractsServersArePublishedInTheOrderItWroteThem()
    {
        var document = Write(
            Handler(),
            identity: new DocumentIdentity(
                null,
                null,
                null,
                [],
                [("https://api.example.com", "production"), ("https://staging.example.com", null)]
            )
        );

        Assert.Equal(
            [("https://api.example.com", "production"), ("https://staging.example.com", null)],
            Servers(document)
        );
    }

    [VerifyTest]
    public void ARelativeServerIsPublished()
    {
        var document = Write(
            Handler(),
            identity: new DocumentIdentity(null, null, null, [], [("/", null)])
        );

        Assert.Equal([("/", null)], Servers(document));
    }

    /// <summary>
    /// The rest of the contract's <c>info</c>, which used to stop at its description.
    /// </summary>
    [VerifyTest]
    public void TheContractsWholeInfoIsPublished()
    {
        var document = Write(Handler(), identity: Identity(LicensedInfo()));

        var info = document.GetProperty("info");

        Assert.Equal("Tickets.", info.GetProperty("summary").GetString());
        Assert.Equal("https://example.com/terms", info.GetProperty("termsOfService").GetString());
        Assert.Equal("Helpdesk", info.GetProperty("contact").GetProperty("name").GetString());
        Assert.Equal("MIT", info.GetProperty("license").GetProperty("name").GetString());
        Assert.Equal("MIT", info.GetProperty("license").GetProperty("identifier").GetString());
        Assert.Equal("public", info.GetProperty("x-audience").GetString());
    }

    /// <summary>OpenAPI 3.0 has no <c>summary</c> and no <c>license.identifier</c>.</summary>
    [VerifyTest]
    public void ADocumentWrittenAs30LeavesOutWhatOnly31Has()
    {
        var info = Write(Handler(), OpenApiVersion.V3_0, Identity(LicensedInfo()))
            .GetProperty("info");

        Assert.False(info.TryGetProperty("summary", out _));
        Assert.Equal("MIT", info.GetProperty("license").GetProperty("name").GetString());
        Assert.False(info.GetProperty("license").TryGetProperty("identifier", out _));
    }

    private static DocumentInfo LicensedInfo() =>
        new(
            "Tickets.",
            "https://example.com/terms",
            "{\"name\":\"Helpdesk\"}",
            "MIT",
            "MIT",
            null,
            "\"x-audience\":\"public\""
        );

    private static DocumentIdentity Identity(DocumentInfo info) =>
        new("Helpdesk", "1.0.0", null, [], null, info);

    /// <summary>The attribute still answers for an application whose contract says nothing.</summary>
    [VerifyTest]
    public void AServerAttributeIsPublishedWhenNoContractDeclaresOne()
    {
        var document = WriteWithServerAttribute("\"https://api.example.com\", \"production\"");

        Assert.Equal([("https://api.example.com", "production")], Servers(document));
    }

    /// <summary>
    /// The contract wins, which is the precedence <c>info</c> already has.
    /// </summary>
    /// <remarks>
    /// Either or rather than a union: an author who wrote both said one thing twice, and merging
    /// them would put the same deployment in the list two ways.
    /// </remarks>
    [VerifyTest]
    public void TheContractsServersWinOverTheAttribute()
    {
        var document = WriteWithServerAttribute(
            "\"https://attribute.example.com\"",
            new DocumentIdentity(null, null, null, [], [("https://contract.example.com", null)])
        );

        Assert.Equal([("https://contract.example.com", null)], Servers(document));
    }

    /// <summary>
    /// Nothing said, nothing written.
    /// </summary>
    /// <remarks>
    /// An absent <c>servers</c> and an empty one are different documents: a reader takes the
    /// absent case as the document's own location and the empty one as served from nowhere.
    /// </remarks>
    [VerifyTest]
    public void AnApplicationThatDeclaresNoServerWritesNoServersKey()
    {
        Assert.False(Write(Handler()).TryGetProperty("servers", out _));

        Assert.False(
            Write(Handler(), identity: new DocumentIdentity(null, null, null, [], []))
                .TryGetProperty("servers", out _)
        );
    }

    [VerifyTest]
    public void DeclaredHeadersAreMergedByWireName()
    {
        var headers = new[]
        {
            new ResponseHeaderModel
            {
                Name = "Location",
                ParameterName = "Location",
                Description = "Where.",
            },
            new ResponseHeaderModel { Name = "location", ParameterName = "Location2" },
        };

        var handler = Handler(
            responses:
            [
                new ResponseSchemaModel(201, "Created.", Schema("Todo")) { Headers = headers },
            ]
        );

        var created = Write(handler)
            .GetProperty("paths")
            .GetProperty("/todos/{id}")
            .GetProperty("get")
            .GetProperty("responses")
            .GetProperty("201");

        var location = Assert.Single(created.GetProperty("headers").EnumerateObject());

        Assert.Equal("Location", location.Name);
        Assert.Equal("Where.", location.Value.GetProperty("description").GetString());
    }

    [VerifyTest]
    public void AValidatedHandlerDeclaresTheFourHundred()
    {
        var handler = Handler();

        handler.HasGeneratedValidation = true;

        var responses = Write(handler)
            .GetProperty("paths")
            .GetProperty("/todos/{id}")
            .GetProperty("get")
            .GetProperty("responses");

        Assert.Equal(
            "#/components/schemas/RequestValidationError",
            responses
                .GetProperty("400")
                .GetProperty("content")
                .GetProperty("application/problem+json")
                .GetProperty("schema")
                .GetProperty("$ref")
                .GetString()
        );
    }

    /// <summary>A handler that declared its own 400 keeps it; the generated one yields.</summary>
    [VerifyTest]
    public void ADeclaredFourHundredWins()
    {
        var handler = Handler(
            responses: [new ResponseSchemaModel(400, "My own.", Schema("Problem"))]
        );

        handler.HasGeneratedValidation = true;

        var responses = Write(handler)
            .GetProperty("paths")
            .GetProperty("/todos/{id}")
            .GetProperty("get")
            .GetProperty("responses");

        Assert.Equal(
            "My own.",
            responses.GetProperty("400").GetProperty("description").GetString()
        );
    }

    #endregion

    #region what reading a body can refuse

    private static RequestParameterInformation BodyParameter(
        ParameterBindType binding = ParameterBindType.Body,
        string type = "Todo"
    ) => new(Type(type), "body", true, null, binding, "body", 0);

    private static string[] ResponseHeaders(JsonElement response) =>
        response.TryGetProperty("headers", out var headers)
            ? headers.EnumerateObject().Select(header => header.Name).ToArray()
            : [];

    [VerifyTest]
    public void AHandlerReadingABodyDeclaresTheFourFifteen()
    {
        var handler = Handler(BodyParameter());

        handler.RequestSchema = Schema("Todo");

        var unsupported = Responses(handler).GetProperty("415");

        Assert.Equal(["Accept", "Accept-Encoding"], ResponseHeaders(unsupported));
        Assert.Equal(
            "#/components/schemas/ErrorModel",
            unsupported
                .GetProperty("content")
                .GetProperty("application/problem+json")
                .GetProperty("schema")
                .GetProperty("$ref")
                .GetString()
        );
    }

    [VerifyTest]
    public void AHandlerReadingNoBodyDeclaresNoFourFifteen()
    {
        Assert.False(Responses(Handler()).TryGetProperty("415", out _));
    }

    /// <summary>
    /// A raw body skips the deserializers, so no <c>Content-Type</c> is refused and only the
    /// coding's 415 is left.
    /// </summary>
    [VerifyTest]
    public void ARawBodyDeclaresTheFourFifteenWithoutAccept()
    {
        var parameter = BodyParameter(type: "Byte[]");

        parameter.IsRawBody = true;

        var handler = Handler(parameter);

        handler.RequestSchema = new HandlerSchema(
            "{\"type\":\"string\",\"format\":\"binary\"}",
            []
        );

        Assert.Equal(["Accept-Encoding"], ResponseHeaders(Responses(handler).GetProperty("415")));
    }

    [VerifyTest]
    public void AFormBoundHandlerDeclaresTheFourFifteen()
    {
        var handler = Handler(BodyParameter(ParameterBindType.Form, "String"));

        Assert.True(Responses(handler).TryGetProperty("415", out _));
    }

    [VerifyTest]
    public void ADeclaredFourFifteenWins()
    {
        var handler = Handler(
            BodyParameter(),
            responses:
            [
                new ResponseSchemaModel(415, "Send JSON.", Schema("Problem"))
                {
                    DeclaredInstance = "global::TestApp.Problem.Default",
                },
            ]
        );

        handler.RequestSchema = Schema("Todo");

        Assert.Equal(
            "Send JSON.",
            Responses(handler).GetProperty("415").GetProperty("description").GetString()
        );
    }

    #endregion

    #region what the router already refused

    private static RequestParameterInformation PathToken(string type = "Int32") =>
        new(TypeDefinition.Get("System", type), "id", true, null, ParameterBindType.Path, "id", 0);

    private static JsonElement Responses(RequestHandlerModel handler) =>
        Write(handler)
            .GetProperty("paths")
            .GetProperty("/todos/{id}")
            .GetProperty("get")
            .GetProperty("responses");

    /// <summary>
    /// The router decides before the binder, so a value the converter would have refused is a 404
    /// and never reaches binding. Both writers used to run: the 404 explained the refusal and the
    /// 400 claimed one the same operation could not produce.
    /// </summary>
    [VerifyTest]
    public void AConstrainedTokenGuaranteeingTheConversionDeclaresNoFourHundred()
    {
        var responses = Responses(Handler(PathToken(), path: "/todos/{id:int}"));

        Assert.False(responses.TryGetProperty("400", out _));
        Assert.True(responses.TryGetProperty("404", out _));
    }

    /// <summary>The same handler with nothing guarding the token: the 400 is real.</summary>
    [VerifyTest]
    public void AnUnconstrainedTokenStillDeclaresTheFourHundred()
    {
        Assert.True(Responses(Handler(PathToken())).TryGetProperty("400", out _));
    }

    /// <summary>
    /// A constraint wider than the type still lets a refusal through - <c>{id:long}</c> admits
    /// 99999999999, which an <c>int</c> parameter refuses - so the 400 stays.
    /// </summary>
    [VerifyTest]
    public void AConstraintWiderThanTheTypeStillDeclaresTheFourHundred()
    {
        Assert.True(
            Responses(Handler(PathToken(), path: "/todos/{id:long}")).TryGetProperty("400", out _)
        );
    }

    /// <summary>
    /// Two 404s reach the wire and a document can write one, so the one it writes says the other
    /// exists. A client author reading the declared body schema is otherwise told nothing about the
    /// empty body they will also be sent.
    /// </summary>
    [VerifyTest]
    public void ADeclaredNotFoundSaysARouteConstraintAnswersItToo()
    {
        var handler = Handler(
            responses: [new ResponseSchemaModel(404, "No such todo", Schema("Problem"))],
            path: "/todos/{id:int}"
        );

        Assert.Equal(
            "No such todo. A token that fails its route constraint answers this status too, "
                + "before the handler and with no body.",
            Responses(handler).GetProperty("404").GetProperty("description").GetString()
        );
    }

    /// <summary>The note is for the operations a route constraint can refuse, and no others.</summary>
    [VerifyTest]
    public void ADeclaredNotFoundOnAnUnconstrainedRouteIsLeftAlone()
    {
        var handler = Handler(
            responses: [new ResponseSchemaModel(404, "No such todo", Schema("Problem"))]
        );

        Assert.Equal(
            "No such todo",
            Responses(handler).GetProperty("404").GetProperty("description").GetString()
        );
    }

    #endregion

    #region the framework's shape beside a declared status

    private static string[] SchemaRefs(RequestHandlerModel handler, int status)
    {
        var schema = Responses(handler)
            .GetProperty(status.ToString())
            .GetProperty("content")
            .GetProperty("application/json")
            .GetProperty("schema");

        return schema.TryGetProperty("oneOf", out var oneOf)
            ? oneOf
                .EnumerateArray()
                .Select(entry => entry.GetProperty("$ref").GetString()!)
                .ToArray()
            : [schema.GetProperty("$ref").GetString()!];
    }

    /// <summary>
    /// A secured operation declaring its own 401 with no instance the framework can send: the
    /// authorization filter's refusal sends <c>ErrorModel</c> there, so both are listed.
    /// </summary>
    [VerifyTest]
    public void ADeclaredStatusWithNoInstanceListsTheFrameworksShapeBeside()
    {
        var handler = Handler(
            responses: [new ResponseSchemaModel(401, "Sign in first.", Schema("SignIn"))],
            security: ["{\"BearerAuth\":[]}"]
        );

        Assert.Equal(
            ["#/components/schemas/SignIn", "#/components/schemas/ErrorModel"],
            SchemaRefs(handler, 401)
        );
    }

    /// <summary>
    /// With an instance, the refusal sends the declared body, and the document lists it alone.
    /// </summary>
    [VerifyTest]
    public void ADeclaredStatusWithAnInstanceListsItAlone()
    {
        var handler = Handler(
            responses:
            [
                new ResponseSchemaModel(401, "Sign in first.", Schema("SignIn"))
                {
                    DeclaredInstance = "global::TestApp.SignIn.Default",
                },
            ],
            security: ["{\"BearerAuth\":[]}"]
        );

        Assert.Equal(["#/components/schemas/SignIn"], SchemaRefs(handler, 401));
    }

    [VerifyTest]
    public void AScopedOperationsDeclared403WithNoInstanceListsTheFrameworksShapeBeside()
    {
        var handler = Handler(
            responses: [new ResponseSchemaModel(403, "Not yours.", Schema("NotYours"))],
            security: ["{\"PetsOAuth\":[\"pets:read\"]}"]
        );

        Assert.Equal(
            ["#/components/schemas/NotYours", "#/components/schemas/ErrorModel"],
            SchemaRefs(handler, 403)
        );
    }

    #endregion

    #region problem records

    private static ResponseSchemaModel Problem(int status, string name) =>
        new(status, "A problem", Schema(name)) { IsProblem = true };

    private static string[] MediaTypes(RequestHandlerModel handler, int status) =>
        Responses(handler)
            .GetProperty(status.ToString())
            .GetProperty("content")
            .EnumerateObject()
            .Select(mediaType => mediaType.Name)
            .ToArray();

    /// <summary>
    /// A problem record is written as application/problem+json, so the status it answers is
    /// published that way rather than as the application/json the rest of the operation uses.
    /// </summary>
    [VerifyTest]
    public void AFailureWhoseBodyIsAProblemRecordIsPublishedAsProblemJson()
    {
        var handler = Handler(responses: [Problem(404, "NotFound"), Problem(409, "Conflict")]);

        Assert.Equal(["application/problem+json"], MediaTypes(handler, 404));
        Assert.Equal(["application/problem+json"], MediaTypes(handler, 409));
    }

    [VerifyTest]
    public void AFailureWhoseBodyIsTheHandlersOwnStaysJson()
    {
        var handler = Handler(
            responses: [new ResponseSchemaModel(404, "No such todo", Schema("ApiError"))]
        );

        Assert.Equal(["application/json"], MediaTypes(handler, 404));
    }

    /// <summary>
    /// Two bodies under one status, one of them a problem record, go out under two media types, so
    /// both are listed.
    /// </summary>
    [VerifyTest]
    public void AStatusMixingAProblemAndAnotherBodyListsBoth()
    {
        var handler = Handler(
            responses:
            [
                Problem(409, "Conflict"),
                new ResponseSchemaModel(409, "Taken", Schema("Taken")),
            ]
        );

        Assert.Equal(["application/json", "application/problem+json"], MediaTypes(handler, 409));
    }

    /// <summary>
    /// Only the JSON entry changes. A MessagePack client is answered a problem in MessagePack.
    /// </summary>
    [VerifyTest]
    public void AProblemRecordKeepsTheOperationsOtherMediaTypes()
    {
        var handler = Handler(responses: [Problem(404, "NotFound")]);

        handler = handler.WithFilters(
            handler.Filters,
            handler.ResponseInformation with
            {
                ProducedContentTypes = "application/x-msgpack",
            }
        );

        Assert.Equal(
            ["application/x-msgpack", "application/problem+json"],
            MediaTypes(handler, 404)
        );
    }

    /// <summary>
    /// A success is never a problem, whatever its body implements.
    /// </summary>
    [VerifyTest]
    public void ASuccessIsNotPublishedAsAProblem()
    {
        var handler = Handler(responses: [Problem(200, "Todo")]);

        Assert.Equal(["application/json"], MediaTypes(handler, 200));
    }

    #endregion
}
