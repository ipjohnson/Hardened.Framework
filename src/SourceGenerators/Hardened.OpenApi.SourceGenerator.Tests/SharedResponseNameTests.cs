using System.Reflection;
using Hardened.Generation;
using Hardened.Generation.Models;
using Hardened.Web.Runtime.Responses;
using Xunit;

namespace Hardened.OpenApi.SourceGenerator.Tests;

/// <summary>
/// A <c>components/responses</c> key that is also the name of a shipped response record.
/// </summary>
/// <remarks>
/// <c>components/responses/NotFound</c> generated <c>Models.NotFound(Problem Body)</c>, and a handler
/// importing the models namespace and <c>Hardened.Web.Runtime.Responses</c> could no longer write
/// <c>new NotFound("ticket", "...")</c>: CS0104. A key over a problem body binds to the shipped
/// record. Any other colliding key generates <c>&lt;Key&gt;Response</c>.
/// </remarks>
public class SharedResponseNameTests
{
    private const string Contract = """
        openapi: "3.0.0"
        info: { title: Tickets, version: "1.0" }
        paths:
          /tickets/{id}:
            get:
              tags: [Ticket]
              operationId: getTicket
              parameters:
                - name: id
                  in: path
                  required: true
                  schema: { type: string }
              responses:
                '200':
                  description: ok
                  content:
                    application/json:
                      schema: { $ref: '#/components/schemas/Ticket' }
                '400':
                  $ref: '#/components/responses/BadRequest'
                '404':
                  $ref: '#/components/responses/NotFound'
                '409':
                  $ref: '#/components/responses/Conflict'
        components:
          responses:
            BadRequest:
              description: The request was malformed.
              content:
                application/json:
                  schema: { $ref: '#/components/schemas/Problem' }
            NotFound:
              description: No ticket with that identifier.
              content:
                application/json:
                  schema: { $ref: '#/components/schemas/Problem' }
            Conflict:
              description: The ticket is being edited elsewhere.
              content:
                application/json:
                  schema: { $ref: '#/components/schemas/ApiError' }
          schemas:
            Ticket:
              type: object
              required: [id]
              properties:
                id: { type: string }
            Problem:
              type: object
              properties:
                type: { type: string }
                title: { type: string }
                status: { type: integer }
                detail: { type: string }
            ApiError:
              type: object
              required: [code, message]
              properties:
                code: { type: string }
                message: { type: string }
        """;

    private static readonly Dictionary<string, string> ResponseModel = new()
    {
        ["HardenedResponseModel"] = "Response",
    };

    private static List<ErrorResponseModel> Errors()
    {
        var model = OpenApiSpecParser.Parse(Contract, "tickets", CancellationToken.None);

        Assert.NotNull(model);

        return model!.Services.Single().Operations.Single().ErrorResponses;
    }

    [VerifyTest]
    public void AProblemResponseKeyedByAShippedRecordBindsToThatRecord()
    {
        var errors = Errors();

        foreach (var status in new[] { 400, 404 })
        {
            var error = errors.Single(candidate => candidate.StatusCode == status);

            Assert.Null(error.Name);
            Assert.Null(error.TypeName);
            Assert.NotNull(ShippedResponses.For(error));
        }
    }

    [VerifyTest]
    public void AnyOtherResponseKeyedByAShippedRecordIsNamedResponse()
    {
        var conflict = Errors().Single(candidate => candidate.StatusCode == 409);

        Assert.Equal("Conflict", conflict.Name);
        Assert.Equal("ConflictResponse", conflict.TypeName);
        Assert.Equal("ConflictException", conflict.ExceptionTypeName);
    }

    [VerifyTest]
    public void AHandlerReturnsTheShippedRecordsUnderTheResponseModel()
    {
        var result = OpenApiGenerator
            .Run(
                Contract,
                OpenApiGenerator.EntryPointWithHandler(
                    """
                    [Handler]
                    public class TicketServiceImpl : ITicketService {
                        public Task<GetTicketResponse> GetTicket(string id) =>
                            Task.FromResult<GetTicketResponse>(
                                id switch {
                                    "" => new BadRequest("An id is required."),
                                    "missing" => new NotFound("ticket", "No such ticket."),
                                    "locked" => new ConflictResponse(new ApiError("locked", "Being edited.")),
                                    _ => new Ticket(id),
                                }
                            );
                    }
                    """
                ),
                buildProperties: ResponseModel
            )
            .AssertNoErrors();

        var generated = result.SourceContaining("petstore.g.cs");

        Assert.DoesNotContain("record NotFound(", generated);
        Assert.DoesNotContain("record BadRequest(", generated);
        Assert.Contains("record ConflictResponse(", generated);
        Assert.Contains("NotFound<global::TestNamespace.Models.Problem>", generated);
    }

    [VerifyTest]
    public void AHandlerThrowsTheShippedRecordsUnderTheThrowsModel()
    {
        OpenApiGenerator
            .Run(
                Contract,
                OpenApiGenerator.EntryPointWithHandler(
                    """
                    [Handler]
                    public class TicketServiceImpl : ITicketService {
                        public Task<Ticket?> GetTicket(string id) =>
                            id switch {
                                "" => throw new BadRequest("An id is required.").AsException(),
                                "missing" => throw new NotFound("ticket", "No such ticket.").AsException(),
                                "locked" => throw new ConflictException(new ApiError("locked", "Being edited.")),
                                _ => Task.FromResult<Ticket?>(new Ticket(id)),
                            };
                    }
                    """
                )
            )
            .AssertNoErrors();
    }

    [VerifyTest]
    public void AProblemResponseOfAnotherFileBindsToTheShippedRecord()
    {
        var result = OpenApiGenerator
            .Run(
                new Dictionary<string, string>
                {
                    ["tickets.yaml"] = """
                    openapi: "3.1.0"
                    info: { title: tickets, version: "1.0" }
                    paths:
                      /tickets/{id}:
                        get:
                          tags: [Ticket]
                          operationId: getTicket
                          parameters:
                            - name: id
                              in: path
                              required: true
                              schema: { type: string }
                          responses:
                            '200':
                              description: ok
                              content:
                                text/plain:
                                  schema: { type: string }
                            '404': { $ref: 'shared.yaml#/components/responses/NotFound' }
                    """,
                    ["shared.yaml"] = """
                    openapi: "3.1.0"
                    info: { title: shared, version: "1.0" }
                    components:
                      schemas:
                        Problem:
                          type: object
                          properties:
                            title: { type: string }
                            status: { type: integer }
                            detail: { type: string }
                      responses:
                        NotFound:
                          description: missing
                          content:
                            application/json:
                              schema: { $ref: '#/components/schemas/Problem' }
                    """,
                },
                OpenApiGenerator.EntryPointWithHandler(
                    """
                    [Handler]
                    public class TicketServiceImpl : ITicketService {
                        public Task<GetTicketResponse> GetTicket(string id) =>
                            Task.FromResult<GetTicketResponse>(
                                id == "missing" ? new NotFound("ticket") : new GetTicketOk(id)
                            );
                    }
                    """
                ),
                ResponseModel
            )
            .AssertNoErrors();

        var emitted = string.Concat(result.GeneratedSources.Values);

        Assert.DoesNotContain("record NotFound", emitted);
        Assert.Contains("NotFound<global::TestNamespace.Models.Problem>", emitted);
    }

    [VerifyTest]
    public void ASchemaNamedAfterAShippedRecordIsQualifiedByTheDocument()
    {
        var spec = Contract
            .Replace("ApiError", "NotFound")
            .Replace("components/responses/NotFound'", "components/responses/Missing'")
            .Replace(
                "    NotFound:\n      description: No ticket",
                "    Missing:\n      description: No ticket"
            );

        var model = OpenApiSpecParser.Parse(spec, "tickets", CancellationToken.None);

        Assert.NotNull(model);
        Assert.Contains(model!.Schemas, schema => schema.Name == "TicketsNotFound");
        Assert.DoesNotContain(model.Schemas, schema => schema.Name == "NotFound");
    }

    /// <summary>
    /// The names the allocator reserves are the records the runtime ships, read back from it.
    /// </summary>
    [VerifyTest]
    public void TheReservedNamesAreTheNonGenericShippedRecords()
    {
        var shipped = typeof(NotFound)
            .Assembly.GetExportedTypes()
            .Where(type =>
                type.Namespace == ShippedResponses.Namespace
                && !type.IsGenericTypeDefinition
                && type.GetMethod("<Clone>$", BindingFlags.Public | BindingFlags.Instance) != null
            )
            .Select(type => type.Name)
            .OrderBy(name => name, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(shipped, ShippedResponses.RecordNames);
    }
}
