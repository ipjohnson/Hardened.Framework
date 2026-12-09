using System.Text.Json;
using CSharpAuthor;
using Hardened.Generation.Models;
using Hardened.SourceGenerator.Models.Request;
using Hardened.SourceGenerator.OpenApiDocument;
using Hardened.SourceGenerator.Requests;
using Hardened.SourceGenerator.Shared;
using Hardened.Web.Runtime.Responses;
using Xunit;

namespace Hardened.OpenApi.SourceGenerator.Tests;

/// <summary>
/// The code-first document writer, through <c>Hardened.Idl.SourceGenerator</c>'s copy of it.
/// </summary>
/// <remarks>
/// <para>
/// <c>OpenApiDocumentGenerator.Write</c> is a pure function over models - no symbols, no
/// compilation - so it can be called directly, which is what reaches the copy this generator ships.
/// The web generator's copy is covered by tests that run a whole generator and read the document
/// back out of the emitted constant; those say nothing about this compilation.
/// </para>
/// <para>
/// Asserted by parsing the JSON rather than by matching text, so a test fails on the document being
/// wrong rather than on the writer having put a comma somewhere new.
/// </para>
/// </remarks>
public class OpenApiDocumentSourceTests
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
        string path = "/todos/{id}",
        string method = "GET",
        int? successStatus = null,
        HandlerSchema? response = null,
        IReadOnlyList<ResponseSchemaModel>? responses = null,
        string? produces = null,
        bool returnsBytesOrText = false
    ) =>
        new(
            new RequestHandlerNameModel(path, method),
            Type("TodoController"),
            "GetTodo",
            TypeDefinition.Get("TestApp.Generated", "TodoController_GetTodo"),
            [],
            new ResponseInformationModel
            {
                ReturnType = Type("Todo"),
                DefaultStatusCode = successStatus,
                ProducedContentTypes = produces,
                ReturnsBytesOrText = returnsBytesOrText,
            },
            []
        )
        {
            ResponseSchema = response,
            ResponseSchemas = responses ?? System.Array.Empty<ResponseSchemaModel>(),
        };

    private static string[] ContentKeys(JsonElement response) =>
        response.GetProperty("content").EnumerateObject().Select(p => p.Name).ToArray();

    private static JsonElement Document(params RequestHandlerModel[] handlers) =>
        JsonDocument.Parse(OpenApiDocumentGenerator.Write(EntryPoint(), handlers, "")).RootElement;

    private static JsonElement Responses(JsonElement document, string path, string verb) =>
        document.GetProperty("paths").GetProperty(path).GetProperty(verb).GetProperty("responses");

    #region the success status

    /// <summary>
    /// The defect nothing covered: DefaultStatusCode existed throughout and was never read, so a
    /// handler declaring 201 published a contract promising 200.
    /// </summary>
    [VerifyTest]
    public void ADeclaredSuccessStatusReachesTheDocument()
    {
        var responses = Responses(
            Document(Handler(method: "POST", successStatus: 201, response: Schema("Todo"))),
            "/todos/{id}",
            "post"
        );

        Assert.True(responses.TryGetProperty("201", out var created));
        Assert.Equal("Created", created.GetProperty("description").GetString());
        Assert.False(responses.TryGetProperty("200", out _));
    }

    [VerifyTest]
    public void AnUndeclaredSuccessStatusIsStillTwoHundred()
    {
        var responses = Responses(
            Document(Handler(response: Schema("Todo"))),
            "/todos/{id}",
            "get"
        );

        Assert.True(responses.TryGetProperty("200", out var ok));
        Assert.Equal("OK", ok.GetProperty("description").GetString());
        Assert.True(ok.TryGetProperty("content", out _));
    }

    /// <summary>
    /// A handler with no body still declares its status, so the operation is not left with an empty
    /// responses object.
    /// </summary>
    [VerifyTest]
    public void AHandlerWithNoBodyStillDeclaresItsStatus()
    {
        var responses = Responses(Document(Handler(successStatus: 204)), "/todos/{id}", "get");

        Assert.True(responses.TryGetProperty("204", out var noContent));
        Assert.False(noContent.TryGetProperty("content", out _));
    }

    #endregion

    #region what an operation produces

    /// <summary>
    /// The defect: an operation the runtime negotiates two representations of advertised one. The
    /// set reached the model and the writer took the substring before the first comma.
    /// </summary>
    [VerifyTest]
    public void EveryDeclaredMediaTypeGetsAContentKey()
    {
        var responses = Responses(
            Document(
                Handler(
                    response: Schema("Todo"),
                    produces: "application/json,application/x-msgpack"
                )
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Equal(
            ["application/json", "application/x-msgpack"],
            ContentKeys(responses.GetProperty("200"))
        );
    }

    /// <summary>
    /// In the declared order rather than sorted. The first is the representation the operation
    /// leads with and the one a client expressing no preference is answered with, and
    /// <c>OpenApiSpecParser</c> reads the keys back in document order, so sorting here would make a
    /// round trip change what the operation prefers.
    /// </summary>
    [VerifyTest]
    public void TheDeclaredOrderIsTheDocumentOrder()
    {
        var responses = Responses(
            Document(
                Handler(
                    response: Schema("Todo"),
                    produces: "application/x-msgpack,application/json"
                )
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Equal(
            ["application/x-msgpack", "application/json"],
            ContentKeys(responses.GetProperty("200"))
        );
    }

    /// <summary>Each key names the same schema: one body, described several ways.</summary>
    [VerifyTest]
    public void EveryKeyNamesTheSameSchema()
    {
        var ok = Responses(
                Document(
                    Handler(
                        response: Schema("Todo"),
                        produces: "application/json,application/x-msgpack"
                    )
                ),
                "/todos/{id}",
                "get"
            )
            .GetProperty("200");

        var content = ok.GetProperty("content");

        Assert.Equal(
            content.GetProperty("application/json").GetProperty("schema").GetRawText(),
            content.GetProperty("application/x-msgpack").GetProperty("schema").GetRawText()
        );
    }

    [VerifyTest]
    public void ADeclaredSetAlsoReachesADeclaredResponse()
    {
        var responses = Responses(
            Document(
                Handler(
                    responses: [Response(200, "Todo")],
                    produces: "application/json,application/x-msgpack"
                )
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Equal(
            ["application/json", "application/x-msgpack"],
            ContentKeys(responses.GetProperty("200"))
        );
    }

    #endregion

    #region what an error goes out as

    /// <summary>
    /// <c>ExceptionResponseSerializer</c> puts the error model through the same locator the success
    /// went through, so an operation declaring MessagePack answers its refusals as MessagePack
    /// wherever a serializer for it is registered. This published <c>application/json</c> for every
    /// operation, and the runtime did not.
    /// </summary>
    [VerifyTest]
    public void AnErrorIsDescribedAsTheDeclaredSet()
    {
        var responses = Responses(
            Document(
                Handler(
                    responses: [Response(200, "Todo"), Response(404, "NotFound")],
                    produces: "application/x-msgpack"
                )
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Equal(
            ["application/x-msgpack", "application/json"],
            ContentKeys(responses.GetProperty("404"))
        );
    }

    /// <summary>
    /// JSON beside the declared set, because the build cannot tell the two outcomes apart. The
    /// exception path falls back to JSON only when nothing registered can write the error model as
    /// any declared type, and what a host registers is not readable from this compilation.
    /// </summary>
    [VerifyTest]
    public void JsonIsListedBesideItBecauseTheFallbackIsReachable()
    {
        var responses = Responses(
            Document(
                Handler(
                    responses: [Response(200, "Todo"), Response(404, "NotFound")],
                    produces: "application/x-msgpack"
                )
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Contains("application/json", ContentKeys(responses.GetProperty("404")));
    }

    /// <summary>
    /// An operation that only produces JSON describes its errors as JSON and nothing else, so this
    /// adds no noise to the documents that have always been right.
    /// </summary>
    [VerifyTest]
    public void AJsonOperationStillDescribesJsonErrorsAlone()
    {
        var responses = Responses(
            Document(
                Handler(
                    responses: [Response(200, "Todo"), Response(404, "NotFound")],
                    produces: "application/json"
                )
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Equal(["application/json"], ContentKeys(responses.GetProperty("404")));
    }

    /// <summary>
    /// A handler holding bytes or text writes them itself, and
    /// <c>RawResponseSerializer.CanProduce</c> refuses a response value that is not already bytes.
    /// So the exception path has nothing producible and commits JSON, which is what the literal
    /// here was always right for.
    /// </summary>
    [VerifyTest]
    public void ARawHandlerKeepsJsonErrorBodies()
    {
        var responses = Responses(
            Document(
                Handler(
                    responses: [Response(200, "Todo"), Response(404, "NotFound")],
                    produces: "image/png",
                    returnsBytesOrText: true
                )
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Equal(["application/json"], ContentKeys(responses.GetProperty("404")));
        Assert.Equal(["image/png"], ContentKeys(responses.GetProperty("200")));
    }

    #endregion

    #region a declared response set

    private static ResponseSchemaModel Response(int status, string? schema = null) =>
        new(status, HttpResponseDescription.For(status), schema == null ? null : Schema(schema));

    [VerifyTest]
    public void EveryDeclaredResponseBecomesAStatus()
    {
        var responses = Responses(
            Document(
                Handler(
                    responses:
                    [
                        Response(200, "Todo"),
                        Response(404, "NotFound"),
                        Response(409, "Conflict"),
                    ]
                )
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Equal(
            ["200", "404", "409"],
            responses.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal)
        );
    }

    [VerifyTest]
    public void EachResponseCarriesItsDescription()
    {
        var responses = Responses(
            Document(Handler(responses: [Response(200, "Todo"), Response(410, "Gone")])),
            "/todos/{id}",
            "get"
        );

        Assert.Equal("OK", responses.GetProperty("200").GetProperty("description").GetString());
        Assert.Equal("Gone", responses.GetProperty("410").GetProperty("description").GetString());
    }

    /// <summary>
    /// A 204 declares no content. A document saying otherwise makes a generated client wait for a
    /// body that is not coming.
    /// </summary>
    [VerifyTest]
    public void ABodylessResponseDeclaresNoContent()
    {
        var responses = Responses(
            Document(Handler(responses: [Response(204), Response(404, "NotFound")])),
            "/todos/{id}",
            "get"
        );

        Assert.False(responses.GetProperty("204").TryGetProperty("content", out _));
        Assert.True(responses.GetProperty("404").TryGetProperty("content", out _));
    }

    /// <summary>
    /// Two shapes under one status is a real declaration rather than a mistake, so the last one must
    /// not silently win.
    /// </summary>
    [VerifyTest]
    public void TwoResponsesSharingAStatusBecomeAOneOf()
    {
        var responses = Responses(
            Document(
                Handler(
                    responses:
                    [
                        Response(200, "Todo"),
                        Response(200, "Archived"),
                        Response(404, "NotFound"),
                    ]
                )
            ),
            "/todos/{id}",
            "get"
        );

        var schema = responses
            .GetProperty("200")
            .GetProperty("content")
            .GetProperty("application/json")
            .GetProperty("schema");

        Assert.True(schema.TryGetProperty("oneOf", out var oneOf));
        Assert.Equal(2, oneOf.GetArrayLength());
    }

    /// <summary>
    /// Written in status order, ordinally, because a document is diffed against the last one as
    /// often as it is read - and responses that moved for no reason are a diff a reviewer has to
    /// work out is empty.
    /// </summary>
    [VerifyTest]
    public void ResponsesAreWrittenInStatusOrder()
    {
        var json = OpenApiDocumentGenerator.Write(
            EntryPoint(),
            [Handler(responses: [Response(503), Response(200, "Todo"), Response(404, "NotFound")])],
            ""
        );

        Assert.True(
            json.IndexOf("\"200\"", StringComparison.Ordinal)
                < json.IndexOf("\"404\"", StringComparison.Ordinal)
        );

        Assert.True(
            json.IndexOf("\"404\"", StringComparison.Ordinal)
                < json.IndexOf("\"503\"", StringComparison.Ordinal)
        );
    }

    /// <summary>
    /// Every schema a response reaches lands in components, so a $ref in the document resolves.
    /// </summary>
    [VerifyTest]
    public void EveryResponseSchemaReachesComponents()
    {
        var document = Document(
            Handler(responses: [Response(200, "Todo"), Response(404, "NotFound")])
        );

        var schemas = document.GetProperty("components").GetProperty("schemas");

        Assert.True(schemas.TryGetProperty("Todo", out _));
        Assert.True(schemas.TryGetProperty("NotFound", out _));
    }

    #endregion

    #region the document itself

    [VerifyTest]
    public void TheDocumentNamesItsVersionAndTitle()
    {
        var document = Document(Handler(response: Schema("Todo")));

        Assert.Equal("3.2.0", document.GetProperty("openapi").GetString());
        Assert.Equal("Application", document.GetProperty("info").GetProperty("title").GetString());
    }

    [VerifyTest]
    public void OperationsAreGroupedUnderTheirPath()
    {
        var document = Document(
            Handler(path: "/todos", method: "GET", response: Schema("Todo")),
            Handler(path: "/todos", method: "POST", successStatus: 201, response: Schema("Todo"))
        );

        var todos = document.GetProperty("paths").GetProperty("/todos");

        Assert.True(todos.TryGetProperty("get", out _));
        Assert.True(todos.TryGetProperty("post", out _));
    }

    /// <summary>
    /// A base path is composed onto every route, so the document describes where the application
    /// answers rather than where its handlers were declared.
    /// </summary>
    [VerifyTest]
    public void ABasePathIsComposedOntoEveryRoute()
    {
        var json = OpenApiDocumentGenerator.Write(
            EntryPoint(),
            [Handler(path: "/todos", response: Schema("Todo"))],
            "/api"
        );

        Assert.Contains("\"/api/todos\"", json);
    }

    #endregion

    #region declared parameter schemas

    private static RequestParameterInformation Bound(ParameterModel? spec) =>
        new(
            TypeDefinition.Get(typeof(string)),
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

    private static RequestHandlerModel WithParameter(RequestParameterInformation parameter) =>
        new(
            new RequestHandlerNameModel("/todos/{id}", "GET"),
            Type("TodoController"),
            "GetTodo",
            TypeDefinition.Get("TestApp.Generated", "TodoController_GetTodo"),
            [parameter],
            new ResponseInformationModel { ReturnType = Type("Todo") },
            []
        )
        {
            ResponseSchema = Schema("Todo"),
        };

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

    /// <summary>
    /// 3.1 aligned exclusive bounds with JSON Schema 2020-12, where the bound is the number. The
    /// boolean-in-a-3.2-document spelling is the defect this replaces.
    /// </summary>
    [VerifyTest]
    public void AnExclusiveBoundIsTheNumberFromThreeOne()
    {
        var schema = LimitSchema(
            Document(
                WithParameter(
                    Bound(
                        new ParameterModel
                        {
                            Name = "limit",
                            In = "query",
                            Type = "number",
                            Minimum = 0,
                            ExclusiveMinimum = true,
                        }
                    )
                )
            )
        );

        Assert.Equal(0, schema.GetProperty("exclusiveMinimum").GetDecimal());
        Assert.False(schema.TryGetProperty("minimum", out _));
    }

    /// <summary>3.0 keeps the boolean spelling beside the bound.</summary>
    [VerifyTest]
    public void AnExclusiveBoundIsTheBooleanInThreeZero()
    {
        var document = JsonDocument
            .Parse(
                OpenApiDocumentGenerator.Write(
                    EntryPoint(),
                    [
                        WithParameter(
                            Bound(
                                new ParameterModel
                                {
                                    Name = "limit",
                                    In = "query",
                                    Type = "number",
                                    Minimum = 0,
                                    ExclusiveMinimum = true,
                                }
                            )
                        ),
                    ],
                    "",
                    OpenApiVersion.V3_0
                )
            )
            .RootElement;

        var schema = LimitSchema(document);

        Assert.Equal(0, schema.GetProperty("minimum").GetDecimal());
        Assert.True(schema.GetProperty("exclusiveMinimum").GetBoolean());
    }

    /// <summary>A declared array parameter keeps its item type and bounds.</summary>
    [VerifyTest]
    public void ADeclaredArrayParameterKeepsItsShape()
    {
        var schema = LimitSchema(
            Document(
                WithParameter(
                    Bound(
                        new ParameterModel
                        {
                            Name = "limit",
                            In = "query",
                            IsArray = true,
                            ArrayItemsType = "string",
                            MinItems = 1,
                            MaxItems = 20,
                        }
                    )
                )
            )
        );

        Assert.Equal("array", schema.GetProperty("type").GetString());
        Assert.Equal("string", schema.GetProperty("items").GetProperty("type").GetString());
        Assert.Equal(1, schema.GetProperty("minItems").GetInt32());
        Assert.Equal(20, schema.GetProperty("maxItems").GetInt32());
    }

    /// <summary>
    /// No declaration, no change: the schema still comes from the C# type, so a handler that
    /// never had a contract publishes exactly what it did before.
    /// </summary>
    [VerifyTest]
    public void AnUndeclaredParameterStillReadsTheCSharpType()
    {
        var schema = LimitSchema(
            Document(
                WithParameter(
                    new RequestParameterInformation(
                        TypeDefinition.Get("System", "Int32"),
                        "limit",
                        false,
                        null,
                        ParameterBindType.QueryString,
                        "limit",
                        0
                    )
                )
            )
        );

        Assert.Equal("integer", schema.GetProperty("type").GetString());
        Assert.Equal("int32", schema.GetProperty("format").GetString());
    }

    #endregion

    #region control characters in prose

    /// <summary>
    /// A description with a second line still yields a document a strict parser accepts.
    /// </summary>
    /// <remarks>
    /// The defect this guards: multi-line contract prose reached <c>description</c> with its
    /// newlines raw, RFC 8259 forbids that, and <c>System.Text.Json</c>, <c>jq</c> and the served
    /// reference page all refused the published document. <see cref="Document"/> parses strictly,
    /// so reaching the assertions at all is most of the test.
    /// </remarks>
    [VerifyTest]
    public void MultiLineDescriptionsSurviveStrictParsing()
    {
        var handler = Handler(
            responses:
            [
                new ResponseSchemaModel(
                    404,
                    "Which one is in the code member,\nbecause one status carries one body.",
                    Schema("Problem")
                ),
            ]
        );

        handler.Description = "Line one.\nLine two.\r\n\tIndented, with a tab.";

        var document = Document(handler);
        var operation = document.GetProperty("paths").GetProperty("/todos/{id}").GetProperty("get");

        Assert.Equal(
            "Line one.\nLine two.\r\n\tIndented, with a tab.",
            operation.GetProperty("description").GetString()
        );
        Assert.Equal(
            "Which one is in the code member,\nbecause one status carries one body.",
            operation
                .GetProperty("responses")
                .GetProperty("404")
                .GetProperty("description")
                .GetString()
        );
    }

    /// <summary>Anything below U+0020 without a short escape goes out as <c>\u</c>.</summary>
    [VerifyTest]
    public void BareControlCharactersAreUnicodeEscaped()
    {
        var handler = Handler(response: Schema("Todo"));

        handler.Description = "before\u0001after";

        var operation = Document(handler)
            .GetProperty("paths")
            .GetProperty("/todos/{id}")
            .GetProperty("get");

        Assert.Equal("before\u0001after", operation.GetProperty("description").GetString());
    }

    #endregion
}
