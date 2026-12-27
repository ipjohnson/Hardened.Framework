using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Hardened.SourceGeneration.Testing;
using Hardened.Web.Runtime.Responses;
using Xunit;

namespace Hardened.OpenApi.SourceGenerator.Tests;

/// <summary>
/// The document a specification-first application publishes, read back out of the generated
/// constant and parsed strictly.
/// </summary>
/// <remarks>
/// <para>
/// Nothing covered this before: the emitter tests assert generated C# and the writer tests drive
/// <c>OpenApiDocumentGenerator</c> over hand-built handler models, so a bridge that dropped a fact
/// between the parsed specification and the writer failed neither. That is exactly what happened -
/// every parameter published as <c>{"type":"string"}</c>, with no enum, no bounds and no default,
/// while the binder and the validators enforced all of them.
/// </para>
/// <para>
/// Parsed with <see cref="JsonDocument"/>, which refuses raw control characters, so these also
/// hold the multi-line-description guarantee end to end.
/// </para>
/// </remarks>
public class SpecFirstDocumentTests
{
    /// <summary>
    /// The shapes the trial found missing: a bounded integer with a default, an enum vocabulary,
    /// and a pattern - declared on parameters, where only body schemas kept their facts.
    /// </summary>
    private const string ConstrainedParameters = """
        openapi: "3.0.0"
        info: { title: Pets, version: "1.0" }
        paths:
          /pets/{petId}:
            get:
              tags: [Pet]
              operationId: getPet
              description: |
                Fetch one pet.
                Second line, because multi-line prose has to survive too.
              parameters:
                - name: petId
                  in: path
                  required: true
                  schema: { type: string, pattern: '^[a-z0-9-]+$' }
                - name: limit
                  in: query
                  schema: { type: integer, format: int32, minimum: 1, maximum: 100, default: 20 }
                - name: status
                  in: query
                  schema: { type: string, enum: [available, pending, sold-out] }
              responses:
                '200':
                  description: A pet
                  content:
                    application/json:
                      schema:
                        $ref: '#/components/schemas/Pet'
        components:
          schemas:
            Pet:
              type: object
              required: [id]
              properties:
                id: { type: string }
        """;

    private static JsonElement PublishedDocumentFor(string spec) => PublishedDocument(spec);

    private static JsonElement PublishedDocument(string spec)
    {
        var result = OpenApiGenerator.Run(spec);

        Assert.Empty(result.Errors);

        return PublishedDocumentFrom(result);
    }

    internal static JsonElement PublishedDocumentFrom(GeneratorResult result)
    {
        var source = result
            .GeneratedSources.First(pair => pair.Key.Contains("OpenApiDocument"))
            .Value;

        var match = Regex.Match(source, @"new byte\[\]\s*\{(.*?)\}\s*;", RegexOptions.Singleline);

        Assert.True(match.Success, "No document byte array in the generated source.");

        var bytes = match
            .Groups[1]
            .Value.Split(
                ',',
                StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries
            )
            .Select(byte.Parse)
            .ToArray();

        using var compressed = new MemoryStream(bytes, writable: false);
        using var gzip = new GZipStream(compressed, CompressionMode.Decompress);
        using var inflated = new MemoryStream();

        gzip.CopyTo(inflated);

        return JsonDocument.Parse(Encoding.UTF8.GetString(inflated.ToArray())).RootElement;
    }

    private static JsonElement Parameter(JsonElement document, string name)
    {
        foreach (
            var parameter in document
                .GetProperty("paths")
                .GetProperty("/pets/{petId}")
                .GetProperty("get")
                .GetProperty("parameters")
                .EnumerateArray()
        )
        {
            if (parameter.GetProperty("name").GetString() == name)
            {
                return parameter;
            }
        }

        throw new Xunit.Sdk.XunitException($"No parameter named '{name}' in the document.");
    }

    [VerifyTest]
    public void ABoundedIntegerParameterKeepsItsTypeBoundsAndDefault()
    {
        var schema = Parameter(PublishedDocument(ConstrainedParameters), "limit")
            .GetProperty("schema");

        Assert.Equal("integer", schema.GetProperty("type").GetString());
        Assert.Equal("int32", schema.GetProperty("format").GetString());
        Assert.Equal(1, schema.GetProperty("minimum").GetDecimal());
        Assert.Equal(100, schema.GetProperty("maximum").GetDecimal());
        Assert.Equal(20, schema.GetProperty("default").GetDecimal());
    }

    [VerifyTest]
    public void AnEnumParameterPublishesItsVocabulary()
    {
        var schema = Parameter(PublishedDocument(ConstrainedParameters), "status")
            .GetProperty("schema");

        Assert.Equal("string", schema.GetProperty("type").GetString());
        Assert.Equal(
            new[] { "available", "pending", "sold-out" },
            schema.GetProperty("enum").EnumerateArray().Select(value => value.GetString())
        );
    }

    [VerifyTest]
    public void APatternedPathParameterPublishesItsPattern()
    {
        var schema = Parameter(PublishedDocument(ConstrainedParameters), "petId")
            .GetProperty("schema");

        Assert.Equal("string", schema.GetProperty("type").GetString());
        Assert.Equal("^[a-z0-9-]+$", schema.GetProperty("pattern").GetString());
    }

    /// <summary>
    /// Parameters whose schema is a reference: one to a component a model property also uses, an
    /// array of the same, and one to a component nothing else reaches.
    /// </summary>
    private const string ReferencedParameters = """
        openapi: "3.0.0"
        info: { title: Tickets, version: "1.0" }
        paths:
          /tickets:
            get:
              tags: [Ticket]
              operationId: listTickets
              parameters:
                - name: status
                  in: query
                  schema:
                    $ref: '#/components/schemas/TicketStatus'
                - name: statuses
                  in: query
                  schema:
                    type: array
                    maxItems: 3
                    items:
                      $ref: '#/components/schemas/TicketStatus'
                - name: priority
                  in: query
                  schema:
                    $ref: '#/components/schemas/Priority'
              responses:
                '200':
                  description: A ticket
                  content:
                    application/json:
                      schema:
                        $ref: '#/components/schemas/Ticket'
        components:
          schemas:
            TicketStatus:
              type: string
              enum: [open, in-progress, closed]
            Priority:
              type: string
              enum: [low, high]
            Ticket:
              type: object
              required: [id, status]
              properties:
                id: { type: string }
                status:
                  $ref: '#/components/schemas/TicketStatus'
        """;

    private static JsonElement TicketParameter(JsonElement document, string name) =>
        document
            .GetProperty("paths")
            .GetProperty("/tickets")
            .GetProperty("get")
            .GetProperty("parameters")
            .EnumerateArray()
            .Single(parameter => parameter.GetProperty("name").GetString() == name)
            .GetProperty("schema");

    /// <summary>
    /// The parameter refers to the component the model property refers to. Written inline, a
    /// client generator made one enum for the parameter and another for the property.
    /// </summary>
    [VerifyTest]
    public void AReferencedParameterSchemaIsPublishedAsTheReference()
    {
        var document = PublishedDocument(ReferencedParameters);

        Assert.Equal(
            """{"$ref":"#/components/schemas/TicketStatus"}""",
            TicketParameter(document, "status").GetRawText()
        );
        Assert.Equal(
            "#/components/schemas/TicketStatus",
            document
                .GetProperty("components")
                .GetProperty("schemas")
                .GetProperty("Ticket")
                .GetProperty("properties")
                .GetProperty("status")
                .GetProperty("$ref")
                .GetString()
        );
    }

    /// <summary>
    /// An array's items keep their reference. They were published as <c>{"type":"string"}</c>,
    /// with no vocabulary at all.
    /// </summary>
    [VerifyTest]
    public void AnArrayParametersItemsKeepTheirReference()
    {
        Assert.Equal(
            """{"type":"array","maxItems":3,"items":{"$ref":"#/components/schemas/TicketStatus"}}""",
            TicketParameter(PublishedDocument(ReferencedParameters), "statuses").GetRawText()
        );
    }

    /// <summary>
    /// A component only a parameter reaches is still published, so the reference resolves.
    /// </summary>
    [VerifyTest]
    public void AComponentOnlyAParameterReachesIsPublished()
    {
        var document = PublishedDocument(ReferencedParameters);

        Assert.Equal(
            """{"$ref":"#/components/schemas/Priority"}""",
            TicketParameter(document, "priority").GetRawText()
        );
        Assert.Equal(
            new[] { "low", "high" },
            document
                .GetProperty("components")
                .GetProperty("schemas")
                .GetProperty("Priority")
                .GetProperty("enum")
                .EnumerateArray()
                .Select(value => value.GetString())
        );
    }

    /// <summary>
    /// The contract's own identity and its security reach the served document. It restated the
    /// module class name, "1.0.0", and no security at all - so a client generated from it renamed
    /// the API and sent unauthenticated requests to operations the service refuses them on.
    /// </summary>
    private const string SecuredContract = """
        openapi: "3.0.0"
        info: { title: Pet Store, version: "2.4.0", description: The pets. }
        security:
          - BearerAuth: []
        paths:
          /pets:
            get:
              tags: [Pet]
              operationId: listPets
              security: []
              responses:
                '200':
                  description: Pets
                  content:
                    application/json:
                      schema:
                        $ref: '#/components/schemas/Pet'
            post:
              tags: [Pet]
              operationId: createPet
              responses:
                '200':
                  description: A pet
                  content:
                    application/json:
                      schema:
                        $ref: '#/components/schemas/Pet'
        components:
          securitySchemes:
            BearerAuth:
              type: http
              scheme: bearer
          schemas:
            Pet:
              type: object
              required: [id]
              properties:
                id: { type: string }
        """;

    [VerifyTest]
    public void TheContractsInfoBlockIsTheDocuments()
    {
        var info = PublishedDocumentFor(SecuredContract).GetProperty("info");

        Assert.Equal("Pet Store", info.GetProperty("title").GetString());
        Assert.Equal("2.4.0", info.GetProperty("version").GetString());
        Assert.Equal("The pets.", info.GetProperty("description").GetString());
    }

    [VerifyTest]
    public void TheDeclaredSchemeIsPublished()
    {
        var scheme = PublishedDocumentFor(SecuredContract)
            .GetProperty("components")
            .GetProperty("securitySchemes")
            .GetProperty("BearerAuth");

        Assert.Equal("http", scheme.GetProperty("type").GetString());
        Assert.Equal("bearer", scheme.GetProperty("scheme").GetString());
    }

    /// <summary>
    /// The secured operation names its requirement; the one that opted out with an empty
    /// security list declares none.
    /// </summary>
    [VerifyTest]
    public void OperationsCarryTheirDeclaredSecurity()
    {
        var paths = PublishedDocumentFor(SecuredContract).GetProperty("paths").GetProperty("/pets");

        var post = paths.GetProperty("post");
        var requirement = Assert.Single(post.GetProperty("security").EnumerateArray());

        Assert.Equal(0, requirement.GetProperty("BearerAuth").GetArrayLength());

        Assert.False(paths.GetProperty("get").TryGetProperty("security", out _));
    }

    /// <summary>
    /// The block scalar's second line reaches <c>description</c> escaped rather than raw - the
    /// published document was not valid JSON before that, and this test cannot parse an invalid
    /// one.
    /// </summary>
    [VerifyTest]
    public void AMultiLineDescriptionSurvivesToTheDocument()
    {
        var operation = PublishedDocument(ConstrainedParameters)
            .GetProperty("paths")
            .GetProperty("/pets/{petId}")
            .GetProperty("get");

        Assert.Contains("Second line", operation.GetProperty("description").GetString());
    }

    #region response metadata

    /// <summary>
    /// The three response facts the served document dropped: a declared header, a non-JSON
    /// success, and the validation 400 the generated filter answers.
    /// </summary>
    private const string ResponseMetadataContract = """
        openapi: "3.0.0"
        info: { title: Labels, version: "1.0" }
        paths:
          /labels:
            post:
              tags: [Label]
              operationId: createLabel
              requestBody:
                required: true
                content:
                  application/json:
                    schema:
                      $ref: '#/components/schemas/NewLabel'
              responses:
                '201':
                  description: Created.
                  headers:
                    Location:
                      description: Where the label lives.
                      schema: { type: string }
                  content:
                    application/json:
                      schema:
                        $ref: '#/components/schemas/Label'
          /labels/{id}/text:
            get:
              tags: [Label]
              operationId: getLabelText
              parameters:
                - name: id
                  in: path
                  required: true
                  schema: { type: string }
              responses:
                '200':
                  description: The label block.
                  content:
                    text/plain:
                      schema: { type: string }
        components:
          schemas:
            Label:
              type: object
              required: [id]
              properties:
                id: { type: string }
            NewLabel:
              type: object
              required: [name]
              properties:
                name: { type: string, minLength: 3 }
        """;

    [VerifyTest]
    public void ADeclaredHeaderReachesTheDocument()
    {
        var created = PublishedDocument(ResponseMetadataContract)
            .GetProperty("paths")
            .GetProperty("/labels")
            .GetProperty("post")
            .GetProperty("responses")
            .GetProperty("201");

        var location = created.GetProperty("headers").GetProperty("Location");

        Assert.Equal("Where the label lives.", location.GetProperty("description").GetString());
        Assert.Equal("string", location.GetProperty("schema").GetProperty("type").GetString());
    }

    /// <summary>
    /// A text/plain success carries its content block. It published the 200 with none, so a
    /// generated client read nothing from a response that carries the body.
    /// </summary>
    [VerifyTest]
    public void ANonJsonSuccessCarriesItsContent()
    {
        var ok = PublishedDocument(ResponseMetadataContract)
            .GetProperty("paths")
            .GetProperty("/labels/{id}/text")
            .GetProperty("get")
            .GetProperty("responses")
            .GetProperty("200");

        var text = ok.GetProperty("content").GetProperty("text/plain");

        Assert.Equal("string", text.GetProperty("schema").GetProperty("type").GetString());
    }

    /// <summary>
    /// An operation with a generated validator declares the 400 that validator answers. Every
    /// constraint failure was a status the document never mentioned.
    /// </summary>
    [VerifyTest]
    public void AValidatedOperationDeclaresTheValidationResponse()
    {
        var document = PublishedDocument(ResponseMetadataContract);

        var badRequest = document
            .GetProperty("paths")
            .GetProperty("/labels")
            .GetProperty("post")
            .GetProperty("responses")
            .GetProperty("400");

        Assert.Equal(
            "#/components/schemas/RequestValidationError",
            badRequest
                .GetProperty("content")
                .GetProperty("application/problem+json")
                .GetProperty("schema")
                .GetProperty("$ref")
                .GetString()
        );

        var schema = document
            .GetProperty("components")
            .GetProperty("schemas")
            .GetProperty("RequestValidationError");

        Assert.Equal("object", schema.GetProperty("type").GetString());

        // A problem document, with the field list as an extension member.
        var properties = schema.GetProperty("properties");

        Assert.True(properties.TryGetProperty("errors", out _));
        Assert.True(properties.TryGetProperty("title", out _));
        Assert.True(properties.TryGetProperty("status", out _));
        Assert.False(properties.TryGetProperty("message", out _));
    }

    #endregion

    #region what the contract says about itself

    /// <summary>
    /// An entry point that also declares <c>[OpenApiInfo]</c>, with a comma in its description.
    /// </summary>
    private const string EntryPointDeclaringInfo = """
        using Hardened.Shared.Runtime.Attributes;
        using Hardened.Web.Runtime.Attributes;

        namespace TestNamespace;

        [HardenedModule]
        [OpenApiInfo("Attribute Title", "9.9", "Parcels, pallets and freight")]
        public partial class TestApp {
        }
        """;

    private static JsonElement Info(string spec, string source)
    {
        var result = OpenApiGenerator.Run(spec, source);

        Assert.Empty(result.Errors);

        return PublishedDocumentFrom(result).GetProperty("info");
    }

    /// <summary>
    /// The contract's own <c>info</c> wins, which is what <c>[OpenApiInfo]</c>'s remarks promise
    /// and what nothing was driving.
    /// </summary>
    [VerifyTest]
    public void TheContractsInfoWinsOverTheAttribute()
    {
        var info = Info(ConstrainedParameters, EntryPointDeclaringInfo);

        Assert.Equal("Pets", info.GetProperty("title").GetString());
        Assert.Equal("1.0", info.GetProperty("version").GetString());
    }

    /// <summary>
    /// A description the contract does not state is taken from the attribute, commas and all - the
    /// reading is the same on both front ends, so H-16's truncation would have shown here too.
    /// </summary>
    [VerifyTest]
    public void ADescriptionTheContractOmitsComesFromTheAttributeWhole()
    {
        var info = Info(ConstrainedParameters, EntryPointDeclaringInfo);

        Assert.True(info.TryGetProperty("description", out var description));
        Assert.Equal("Parcels, pallets and freight", description.GetString());
    }

    #endregion

    #region What the runtime answers

    /// <summary>
    /// A guarded, rate-limited, bounded operation the contract describes as none of those things.
    /// </summary>
    /// <remarks>
    /// The three guards a described service can carry. The deadline is in the contract, because
    /// that is where a described one is written; the other two are on the implementation, because
    /// a generated signature has nowhere to put them.
    /// </remarks>
    private const string GuardedOperation = """
        openapi: "3.0.0"
        info: { title: Dispatch, version: "1.0" }
        paths:
          /quotes:
            get:
              tags: [Quote]
              operationId: getQuote
              x-hardened-timeout: 2000
              security:
                - dispatchOAuth: ["quotes:read"]
              responses:
                '200':
                  description: A quote
                  content:
                    application/json:
                      schema: { type: string }
        components:
          securitySchemes:
            dispatchOAuth:
              type: oauth2
              flows:
                clientCredentials:
                  tokenUrl: https://example.test/token
                  scopes: { "quotes:read": Read quotes }
        """;

    private static readonly string GuardedHandler = OpenApiGenerator.EntryPointWithHandler(
        """
        [Handler]
        public class QuoteServiceImpl : IQuoteService {
            [Hardened.Requests.Runtime.RateLimiting.RateLimit(PermitLimit = 2)]
            [Hardened.Requests.Runtime.Authorization.AuthorizeGrants("quotes:read")]
            [AnswersHeader(200, "X-Quote-Source", Description = "Which book priced it.")]
            [ReadsHeader("X-Quote-Currency", Description = "The currency to price in.")]
            public Task<string> GetQuote() => Task.FromResult("40.00");
        }
        """
    );

    private static JsonElement GuardedOperationElement()
    {
        var result = OpenApiGenerator.Run(GuardedOperation, GuardedHandler);

        Assert.Empty(result.Errors);

        return PublishedDocumentFrom(result)
            .GetProperty("paths")
            .GetProperty("/quotes")
            .GetProperty("get");
    }

    private static JsonElement GuardedResponses()
    {
        var result = OpenApiGenerator.Run(GuardedOperation, GuardedHandler);

        Assert.Empty(result.Errors);

        return PublishedDocumentFrom(result)
            .GetProperty("paths")
            .GetProperty("/quotes")
            .GetProperty("get")
            .GetProperty("responses");
    }

    /// <summary>
    /// A rate limit written on the implementation reaches the document, as it does code-first.
    /// </summary>
    /// <remarks>
    /// The filter always travelled - <c>RequestModelBuilder.EnrichWithHandlerFilters</c> appends
    /// it - so the runtime refused the third call with a 429 that the document did not mention,
    /// and a generated client had no branch for it.
    /// </remarks>
    [VerifyTest]
    public void ARateLimitOnTheImplementationPublishesItsRefusal()
    {
        var refusal = GuardedResponses().GetProperty("429");

        Assert.Contains("allowance", refusal.GetProperty("description").GetString());
        Assert.Equal(
            "#/components/schemas/ErrorModel",
            refusal
                .GetProperty("content")
                .GetProperty("application/problem+json")
                .GetProperty("schema")
                .GetProperty("$ref")
                .GetString()
        );
    }

    /// <summary>An authorization attribute on the implementation, on the same terms.</summary>
    [VerifyTest]
    public void AnAuthorizationAttributeOnTheImplementationPublishesItsRefusal() =>
        Assert.Contains(
            "does not hold",
            GuardedResponses().GetProperty("403").GetProperty("description").GetString()
        );

    /// <summary>
    /// The contract's own deadline, whose status nothing published while
    /// <c>x-hardened-timeout</c> published the budget beside it.
    /// </summary>
    [VerifyTest]
    public void ADescribedDeadlinePublishesTheStatusItAnswers()
    {
        var responses = GuardedResponses();

        Assert.Contains(
            "budget",
            responses.GetProperty("504").GetProperty("description").GetString()
        );
        Assert.Equal(
            "#/components/schemas/ErrorModel",
            responses
                .GetProperty("504")
                .GetProperty("content")
                .GetProperty("application/problem+json")
                .GetProperty("schema")
                .GetProperty("$ref")
                .GetString()
        );
    }

    /// <summary>
    /// A map, which the described schema writer had no branch for at all: the member took the
    /// scalar writer's <c>string</c> default while the wire carried an object.
    /// </summary>
    [VerifyTest]
    public void AMapInTheContractIsPublishedAsAMap()
    {
        var byStatus = PublishedDocument(MappedBody)
            .GetProperty("components")
            .GetProperty("schemas")
            .GetProperty("Report")
            .GetProperty("properties")
            .GetProperty("byStatus");

        Assert.Equal("object", byStatus.GetProperty("type").GetString());
        Assert.Equal(
            "integer",
            byStatus.GetProperty("additionalProperties").GetProperty("type").GetString()
        );
    }

    private const string MappedBody = """
        openapi: "3.0.0"
        info: { title: Dispatch, version: "1.0" }
        paths:
          /reports:
            get:
              operationId: getReport
              responses:
                '200':
                  description: A report
                  content:
                    application/json:
                      schema: { $ref: '#/components/schemas/Report' }
        components:
          schemas:
            Report:
              type: object
              properties:
                byStatus:
                  type: object
                  additionalProperties: { type: integer }
        """;

    /// <summary>
    /// A header written on a described handler reaches its document, the way one written on an
    /// attribute-routed handler does.
    /// </summary>
    /// <remarks>
    /// The implementation is the only place an author can write anything about a described
    /// operation - its signature is generated - so a header the handler sends had nowhere to be
    /// declared and the document described the response as bare.
    /// </remarks>
    [VerifyTest]
    public void AHeaderDeclaredOnADescribedHandlerReachesItsDocument() =>
        Assert.Equal(
            "Which book priced it.",
            GuardedOperationElement()
                .GetProperty("responses")
                .GetProperty("200")
                .GetProperty("headers")
                .GetProperty("X-Quote-Source")
                .GetProperty("description")
                .GetString()
        );

    /// <summary>And a header it says it reads becomes a parameter a generated client can send.</summary>
    [VerifyTest]
    public void AHeaderADescribedHandlerReadsBecomesAParameter()
    {
        var parameters = GuardedOperationElement().GetProperty("parameters");

        var declared = parameters
            .EnumerateArray()
            .Single(parameter => parameter.GetProperty("name").GetString() == "X-Quote-Currency");

        Assert.Equal("header", declared.GetProperty("in").GetString());
        Assert.False(declared.GetProperty("required").GetBoolean());
        Assert.Equal("The currency to price in.", declared.GetProperty("description").GetString());
    }

    /// <summary>
    /// The rate limiter's <c>Retry-After</c>, which travels on the attribute rather than being
    /// written by hand.
    /// </summary>
    [VerifyTest]
    public void ARateLimitPublishesTheHeaderItWrites() =>
        Assert.True(
            GuardedOperationElement()
                .GetProperty("responses")
                .GetProperty("429")
                .GetProperty("headers")
                .TryGetProperty("Retry-After", out _)
        );

    /// <summary>Described responses are in status order too, synthesized ones included.</summary>
    [VerifyTest]
    public void DescribedResponsesAreInStatusOrder()
    {
        var statuses = GuardedOperationElement()
            .GetProperty("responses")
            .EnumerateObject()
            .Select(status => int.Parse(status.Name))
            .ToList();

        Assert.True(statuses.Count > 2);
        Assert.Equal(statuses.OrderBy(status => status).ToList(), statuses);
    }

    #endregion

    #region what a described operation produces

    /// <summary>
    /// A contract offering two representations of one response.
    /// </summary>
    private const string TwoMediaTypes = """
        openapi: "3.0.0"
        info: { title: Pets, version: "1.0" }
        paths:
          /pets/{petId}:
            get:
              tags: [Pet]
              operationId: getPet
              parameters:
                - name: petId
                  in: path
                  required: true
                  schema: { type: string }
              responses:
                '200':
                  description: A pet
                  content:
                    application/json:
                      schema:
                        $ref: '#/components/schemas/Pet'
                    application/x-msgpack:
                      schema:
                        $ref: '#/components/schemas/Pet'
        components:
          schemas:
            Pet:
              type: object
              required: [id]
              properties:
                id: { type: string }
        """;

    /// <summary>
    /// A specification-first document is generated from the normalised model, not served verbatim,
    /// so the writer's shortcuts are this front end's too. The parser collected both media types
    /// and the writer published the first, which is the same defect code-first had and was easy to
    /// mistake for a code-first-only one.
    /// </summary>
    [VerifyTest]
    public void BothDeclaredMediaTypesReachThePublishedDocument()
    {
        var content = PublishedDocument(TwoMediaTypes)
            .GetProperty("paths")
            .GetProperty("/pets/{petId}")
            .GetProperty("get")
            .GetProperty("responses")
            .GetProperty("200")
            .GetProperty("content");

        Assert.Equal(
            ["application/json", "application/x-msgpack"],
            content.EnumerateObject().Select(media => media.Name)
        );
    }

    /// <summary>The same contract, leading with MessagePack.</summary>
    private const string MsgpackFirst = """
        openapi: "3.0.0"
        info: { title: Pets, version: "1.0" }
        paths:
          /pets/{petId}:
            get:
              tags: [Pet]
              operationId: getPet
              parameters:
                - name: petId
                  in: path
                  required: true
                  schema: { type: string }
              responses:
                '200':
                  description: A pet
                  content:
                    application/x-msgpack:
                      schema:
                        $ref: '#/components/schemas/Pet'
                    application/json:
                      schema:
                        $ref: '#/components/schemas/Pet'
        components:
          schemas:
            Pet:
              type: object
              required: [id]
              properties:
                id: { type: string }
        """;

    /// <summary>
    /// Which makes the document a round trip: <c>OpenApiSpecParser</c> reads these keys back into
    /// <c>ProducedContentTypes</c> in document order, so a service generated from a published
    /// document negotiates the set the original contract declared, in the order it declared it.
    /// </summary>
    [VerifyTest]
    public void TheKeysAreInTheOrderTheContractDeclaredThem()
    {
        var content = PublishedDocument(MsgpackFirst)
            .GetProperty("paths")
            .GetProperty("/pets/{petId}")
            .GetProperty("get")
            .GetProperty("responses")
            .GetProperty("200")
            .GetProperty("content");

        Assert.Equal(
            ["application/x-msgpack", "application/json"],
            content.EnumerateObject().Select(media => media.Name)
        );
    }

    #endregion
}
