using System.Text.Json;
using Hardened.Requests.Abstract.Responses;
using Hardened.SourceGeneration.Testing;
using Hardened.Web.Runtime.Attributes;
using Hardened.Web.Runtime.Responses;
using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using Xunit;

namespace Hardened.Web.SourceGenerator.Tests;

/// <summary>
/// The <c>responses</c> object a code-first operation publishes.
///
/// <para>
/// This wrote a single hardcoded <c>"200"</c> for every operation until response sets existed, and
/// both halves of that were wrong. Any other status a handler could answer with was absent, so a
/// client generated from the document had no branch for a 404 the handler returns on every miss.
/// And the success status was not read from the model at all, so <c>[Post(SuccessStatus = 201)]</c>
/// published a contract promising 200.
/// </para>
///
/// <para>
/// Nothing covered the second one, which is why it survived: no code-first document test used
/// <c>SuccessStatus</c>. The first test below is that assertion.
/// </para>
/// </summary>
public class ResponseSetDocumentTests
{
    private static readonly Type[] Anchors = [typeof(GetAttribute), typeof(Response<,>)];

    private static JsonElement Document(string handlers)
    {
        var result = GeneratorTestHarness.Run(
            $$"""
            using System.Threading.Tasks;
            using Hardened.Requests.Abstract.Responses;
            using Hardened.Web.Runtime.Responses;
            using Hardened.Shared.Runtime.Attributes;
            using Hardened.Web.Runtime.Attributes;

            namespace TestApp;

            [HardenedModule]
            {{GeneratedOpenApiDocument.EnableAttribute}}
            public partial class TestApplication { }

            public record Todo(int Id, string Title);
            public record Archived(int Id);

            public class TodoController {
            {{handlers}}
            }
            """,
            new WebLibrarySourceGenerator(),
            Anchors
        );

        var source = result
            .GeneratedSources.First(pair => pair.Key.Contains("OpenApiDocument"))
            .Value;

        return JsonDocument.Parse(GeneratedOpenApiDocument.Extract(source)).RootElement;
    }

    private static JsonElement Responses(JsonElement document, string path, string method) =>
        document
            .GetProperty("paths")
            .GetProperty(path)
            .GetProperty(method)
            .GetProperty("responses");

    private static IEnumerable<string> Statuses(JsonElement responses) =>
        responses.EnumerateObject().Select(p => p.Name).OrderBy(n => n, StringComparer.Ordinal);

    #region the success status

    /// <summary>
    /// The bug nothing covered. A handler declaring 201 published 200, and a create-then-poll
    /// client acts on the difference.
    /// </summary>
    [VerifyTest]
    public void ADeclaredSuccessStatusReachesTheDocument()
    {
        var responses = Responses(
            Document(
                """
                    [Post("/todos", SuccessStatus = 201)]
                    public Todo Create() => new Todo(1, "t");
                """
            ),
            "/todos",
            "post"
        );

        Assert.Equal(new[] { "201" }, Statuses(responses));
        Assert.Equal(
            "Created",
            responses.GetProperty("201").GetProperty("description").GetString()
        );
    }

    /// <summary>
    /// A handler that declares nothing still publishes 200, which is every application that existed
    /// before this changed.
    /// </summary>
    [VerifyTest]
    public void AnUndeclaredSuccessStatusIsStillTwoHundred()
    {
        var responses = Responses(
            Document(
                """
                    [Get("/todos/{id}")]
                    public Todo ById(string id) => new Todo(1, "t");
                """
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Equal(new[] { "200" }, Statuses(responses));
        Assert.Equal("OK", responses.GetProperty("200").GetProperty("description").GetString());
        Assert.True(responses.GetProperty("200").TryGetProperty("content", out _));
    }

    #endregion

    #region the whole response set

    /// <summary>
    /// The point of C.5: every status the handler can answer with, not only the one it succeeds
    /// with.
    /// </summary>
    [VerifyTest]
    public void EveryDeclaredCaseBecomesAResponse()
    {
        var responses = Responses(
            Document(
                """
                    [Get("/todos/{id}")]
                    public Response<Todo, NotFound, Conflict> ById(string id) => new Todo(1, "t");
                """
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Equal(new[] { "200", "404", "409" }, Statuses(responses));
    }

    /// <summary>
    /// Each carries the status's registered name, because a description is read by whoever reads
    /// the document and that is the one thing they already know the status by.
    /// </summary>
    [VerifyTest]
    public void EachResponseCarriesItsReasonPhrase()
    {
        var responses = Responses(
            Document(
                """
                    [Get("/todos/{id}")]
                    public Response<Todo, NotFound, Gone> ById(string id) => new Todo(1, "t");
                """
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Equal("OK", responses.GetProperty("200").GetProperty("description").GetString());
        Assert.Equal(
            "Not Found",
            responses.GetProperty("404").GetProperty("description").GetString()
        );
        Assert.Equal("Gone", responses.GetProperty("410").GetProperty("description").GetString());
    }

    /// <summary>
    /// The success case takes the endpoint's status, so the whole set moves with it rather than the
    /// annotated cases moving and the success case staying at 200.
    /// </summary>
    [VerifyTest]
    public void TheSuccessCaseOfASetTakesTheEndpointStatus()
    {
        var responses = Responses(
            Document(
                """
                    [Post("/todos", SuccessStatus = 201)]
                    public Response<Todo, Conflict> Create() => new Todo(1, "t");
                """
            ),
            "/todos",
            "post"
        );

        Assert.Equal(new[] { "201", "409" }, Statuses(responses));
    }

    /// <summary>
    /// A 204 declares no content. A document that says otherwise makes a generated client wait for
    /// a body that is not coming.
    /// </summary>
    [VerifyTest]
    public void ABodylessCaseDeclaresNoContent()
    {
        var responses = Responses(
            Document(
                """
                    [Delete("/todos/{id}")]
                    public Response<NoContent, NotFound> Remove(string id) => new NoContent();
                """
            ),
            "/todos/{id}",
            "delete"
        );

        Assert.Equal(new[] { "204", "404" }, Statuses(responses));
        Assert.False(responses.GetProperty("204").TryGetProperty("content", out _));
        Assert.True(responses.GetProperty("404").TryGetProperty("content", out _));
    }

    /// <summary>
    /// A set whose success case is bytes publishes them as bytes: the media type it declared,
    /// carrying <c>{"type":"string","format":"binary"}</c>, which is exactly what the same handler
    /// returning them bare publishes.
    /// </summary>
    /// <remarks>
    /// It published <c>"200": {"description":"OK"}</c> and nothing else. The case type resolved to
    /// no symbol at all - <c>Compilation.GetTypeByMetadataName</c> answers null for
    /// <c>System.Byte[]</c>, since an array type has no metadata name - so the schema was written
    /// from nothing and the operation described no success body.
    /// </remarks>
    [VerifyTest]
    public void ASetAnsweringWithBytesPublishesThem()
    {
        var responses = Responses(
            Document(
                """
                    [Get("/todos/{id}/blob")]
                    [Produces("application/octet-stream")]
                    public Response<byte[], NotFound> Blob(string id) => new byte[] { 1 };
                """
            ),
            "/todos/{id}/blob",
            "get"
        );

        var success = responses.GetProperty("200").GetProperty("content");

        Assert.Equal(
            "binary",
            success
                .GetProperty("application/octet-stream")
                .GetProperty("schema")
                .GetProperty("format")
                .GetString()
        );
    }

    /// <remarks>
    /// <c>Stream</c> resolves by name where <c>byte[]</c> does not, so it published the binary
    /// schema already. It is here because the two have to stay one answer.
    /// </remarks>
    [VerifyTest]
    public void ASetAnsweringWithAStreamPublishesTheSameThing()
    {
        var responses = Responses(
            Document(
                """
                    [Get("/todos/{id}/stream")]
                    [Produces("application/octet-stream")]
                    public Response<System.IO.Stream, NotFound> Streamed(string id) =>
                        System.IO.Stream.Null;
                """
            ),
            "/todos/{id}/stream",
            "get"
        );

        Assert.Equal(
            "binary",
            responses
                .GetProperty("200")
                .GetProperty("content")
                .GetProperty("application/octet-stream")
                .GetProperty("schema")
                .GetProperty("format")
                .GetString()
        );
    }

    /// <summary>
    /// The refusal is a model, and a model is JSON: a problem record, so problem JSON. The declared
    /// media type describes the success case, so publishing it on the 404 promised a shape nothing
    /// can write: an octet-stream <c>NotFound</c>.
    /// </summary>
    [VerifyTest]
    public void TheRefusalOfASetAnsweringWithBytesStaysJson()
    {
        var responses = Responses(
            Document(
                """
                    [Get("/todos/{id}/blob")]
                    [Produces("application/octet-stream")]
                    public Response<byte[], NotFound> Blob(string id) => new byte[] { 1 };
                """
            ),
            "/todos/{id}/blob",
            "get"
        );

        var refusal = responses.GetProperty("404").GetProperty("content");

        Assert.True(refusal.TryGetProperty("application/problem+json", out _));
        Assert.False(refusal.TryGetProperty("application/octet-stream", out _));
    }

    /// <summary>
    /// Two shapes under one status is a real declaration rather than a mistake, so the last one must
    /// not silently win.
    /// </summary>
    [VerifyTest]
    public void TwoCasesSharingAStatusBecomeAOneOf()
    {
        var responses = Responses(
            Document(
                """
                    [Get("/todos/{id}")]
                    public Response<Todo, Archived, NotFound> ById(string id) => new Todo(1, "t");
                """
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Equal(new[] { "200", "404" }, Statuses(responses));

        var schema = responses
            .GetProperty("200")
            .GetProperty("content")
            .GetProperty("application/json")
            .GetProperty("schema");

        Assert.True(schema.TryGetProperty("oneOf", out var oneOf));
        Assert.Equal(2, oneOf.GetArrayLength());
    }

    /// <summary>
    /// The wrapper must never appear. Writing its schema would offer a component whose only member
    /// is an untyped <c>Value</c> as the contract for the 200.
    /// </summary>
    [VerifyTest]
    public void TheResponseWrapperIsNeverASchemaComponent()
    {
        var document = Document(
            """
                [Get("/todos/{id}")]
                public Response<Todo, NotFound> ById(string id) => new Todo(1, "t");
            """
        );

        if (document.TryGetProperty("components", out var components))
        {
            foreach (var schema in components.GetProperty("schemas").EnumerateObject())
            {
                Assert.DoesNotContain("Response", schema.Name, StringComparison.Ordinal);
            }
        }
    }

    /// <summary>
    /// A case that carries headers declares them. <c>Created&lt;T&gt;</c> always sends its
    /// Location - the runtime applies it through <c>IProvidesResponseHeaders</c> - and the
    /// document described the 201 as bare: the selector detected the interface and threw the
    /// names away as a boolean.
    /// </summary>
    [VerifyTest]
    public void ACaseThatCarriesHeadersDeclaresThem()
    {
        var responses = Responses(
            Document(
                """
                    [Post("/todos")]
                    public Response<Created<Todo>, Conflict> Create() =>
                        new Created<Todo>(new Todo(1, "t"), "/todos/1");
                """
            ),
            "/todos",
            "post"
        );

        var created = responses.GetProperty("201");

        Assert.True(created.GetProperty("headers").TryGetProperty("Location", out var location));
        Assert.Equal("string", location.GetProperty("schema").GetProperty("type").GetString());

        Assert.False(responses.GetProperty("409").TryGetProperty("headers", out _));
    }

    /// <summary>
    /// A header the convention cannot name truthfully is omitted rather than invented.
    /// RateLimited applies Retry-After from a TimeSpan, which is not a string parameter, and
    /// "Detail" is the problem body's prose - so the 429 declares no headers instead of wrong
    /// ones.
    /// </summary>
    [VerifyTest]
    public void AHeaderTheConventionCannotNameIsOmitted()
    {
        var responses = Responses(
            Document(
                """
                    [Get("/todos/{id}")]
                    public Response<Todo, RateLimited> ById(string id) => new Todo(1, "t");
                """
            ),
            "/todos/{id}",
            "get"
        );

        Assert.False(responses.GetProperty("429").TryGetProperty("headers", out _));
        Assert.False(responses.GetProperty("429").TryGetProperty("Detail", out _));
    }

    /// <summary>
    /// A response whose headers are chosen at run time declares none, rather than the names of the
    /// parameters a convenience constructor takes.
    /// </summary>
    /// <remarks>
    /// <c>Ok&lt;T&gt;</c> is the only shipped response with a second constructor, and widest-wins
    /// picked it: <c>(T value, string headerName, string headerValue)</c> against the primary's
    /// <c>(T Value, IReadOnlyDictionary&lt;string, string&gt; Headers)</c>. Every 200 a handler
    /// declared <c>Ok&lt;T&gt;</c> for published <c>headerName</c> and <c>headerValue</c> as header
    /// names, which no response carries. The primary is what the convention reads now, and its
    /// dictionary is not a string parameter - so a type whose headers are supplied rather than
    /// fixed declares nothing, which is the truth about it.
    /// </remarks>
    [VerifyTest]
    public void AResponseWithRuntimeChosenHeadersDeclaresNone()
    {
        var responses = Responses(
            Document(
                """
                    [Get("/todos/{id}")]
                    public Response<Ok<Todo>, NotFound> ById(string id) =>
                        new Ok<Todo>(new Todo(1, "t"));
                """
            ),
            "/todos/{id}",
            "get"
        );

        var ok = responses.GetProperty("200");

        Assert.False(ok.TryGetProperty("headers", out _));
    }

    /// <summary>
    /// The case beside it still declares the header it always sends, so the change is to
    /// <c>Ok&lt;T&gt;</c> rather than to the convention.
    /// </summary>
    [VerifyTest]
    public void ACaseWithOneConstructorStillDeclaresItsHeader()
    {
        var responses = Responses(
            Document(
                """
                    [Post("/todos")]
                    public Response<Created<Todo>, Ok<Todo>> Create() =>
                        new Created<Todo>(new Todo(1, "t"), "/todos/1");
                """
            ),
            "/todos",
            "post"
        );

        Assert.True(
            responses.GetProperty("201").GetProperty("headers").TryGetProperty("Location", out _)
        );

        Assert.False(responses.GetProperty("200").TryGetProperty("headers", out _));
    }

    #endregion

    #region the statuses the framework itself answers

    /// <summary>
    /// A bound value that fails to parse never reaches the handler:
    /// <c>StringConverterService.Parse</c> answers 400 with the validation envelope. The gate used
    /// to require a generated validator, so a documented 400 depended on the operation happening
    /// to declare a constraint - binding an <c>int</c> was enough to answer one and the document
    /// said nothing.
    /// </summary>
    [VerifyTest]
    public void ABindingRefusalPublishesTheFourHundred()
    {
        var responses = Responses(
            Document(
                """
                    [Get("/todos/{id}")]
                    public Todo ById(int id) => new Todo(id, "t");
                """
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Equal(new[] { "200", "400" }, Statuses(responses));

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

    /// <summary>A string binds as itself and cannot fail conversion, so nothing is added.</summary>
    [VerifyTest]
    public void AStringBoundOperationPublishesNoFourHundred()
    {
        var responses = Responses(
            Document(
                """
                    [Get("/todos/{title}")]
                    public Todo ByTitle(string title) => new Todo(1, title);
                """
            ),
            "/todos/{title}",
            "get"
        );

        Assert.Equal(new[] { "200" }, Statuses(responses));
    }

    /// <summary>
    /// A value that violates a route constraint means the route did not match, and the answer is
    /// the router's bodyless 404. The constraint is stripped from the path template, so this entry
    /// is the one trace of it the document carries.
    ///
    /// <para>
    /// And no 400 beside it: <c>:int</c> is the same test the converter would make, so the value
    /// that would have failed to bind was refused a step earlier. The same handler with a bare
    /// <c>{id}</c> is <see cref="ABindingRefusalPublishesTheFourHundred"/>.
    /// </para>
    /// </summary>
    [VerifyTest]
    public void AConstrainedPathTokenPublishesTheFourOhFourAndNoFourHundred()
    {
        var responses = Responses(
            Document(
                """
                    [Get("/todos/{id:int}")]
                    public Todo ById(int id) => new Todo(id, "t");
                """
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Equal(new[] { "200", "404" }, Statuses(responses));
        Assert.False(responses.GetProperty("404").TryGetProperty("content", out _));
    }

    /// <summary>
    /// An operation that declares its own 404 keeps its own description, and gains a sentence: the
    /// router answers the same status with no body, which is the other 404 a caller can be sent and
    /// the one a document cannot key separately.
    /// </summary>
    [VerifyTest]
    public void ADeclaredFourOhFourIsNotOverwritten()
    {
        var responses = Responses(
            Document(
                """
                    [Get("/todos/{id:int}")]
                    public Response<Todo, NotFound> ById(int id) => new Todo(id, "t");
                """
            ),
            "/todos/{id}",
            "get"
        );

        Assert.Equal(new[] { "200", "404" }, Statuses(responses));

        var notFound = responses.GetProperty("404");

        Assert.True(notFound.TryGetProperty("content", out _));
        Assert.Contains(
            "A token that fails its route constraint answers this status too",
            notFound.GetProperty("description").GetString()
        );
    }

    #endregion

    #region it is still a document

    /// <summary>
    /// Parsed by <c>Microsoft.OpenApi</c> rather than only by assertions on characters this
    /// generator wrote, for the reason <c>OpenApiRoundTripTests</c> gives: a misunderstanding shared
    /// between a writer and its own reader agrees with itself and passes.
    /// </summary>
    [VerifyTest]
    public void AResponseSetDocumentParsesAsOpenApi()
    {
        var result = GeneratorTestHarness.Run(
            $$"""
            using Hardened.Requests.Abstract.Responses;
            using Hardened.Web.Runtime.Responses;
            using Hardened.Shared.Runtime.Attributes;
            using Hardened.Web.Runtime.Attributes;

            namespace TestApp;

            [HardenedModule]
            {{GeneratedOpenApiDocument.EnableAttribute}}
            public partial class TestApplication { }

            public record Todo(int Id, string Title);

            public class TodoController {
                [Get("/todos/{id}")]
                public Response<Todo, NotFound, Conflict, NoContent> ById(string id) =>
                    new Todo(1, "t");
            }
            """,
            new WebLibrarySourceGenerator(),
            Anchors
        );

        var json = GeneratedOpenApiDocument.Extract(
            result.GeneratedSources.First(pair => pair.Key.Contains("OpenApiDocument")).Value
        );

        var read = OpenApiDocument.Parse(json, "json");

        Assert.Empty(read.Diagnostic?.Errors ?? []);

        var operation = read.Document!.Paths["/todos/{id}"].Operations![HttpMethod.Get];

        Assert.Equal(
            new[] { "200", "204", "404", "409" },
            operation.Responses!.Keys.OrderBy(k => k, StringComparer.Ordinal)
        );
    }

    #endregion
}
