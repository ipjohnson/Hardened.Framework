using System.Linq;
using System.Threading;
using Hardened.Generation.Models;
using Hardened.Idl;
using Hardened.OpenApi.SourceGenerator;
using Xunit;

namespace Hardened.OpenApi.BuildTask.Tests;

/// <summary>
/// <c>HOAT039</c>: a body declared at the validation status with no member to carry the field
/// errors.
/// </summary>
/// <remarks>
/// A validation failure answers with that body, so a client reading it cannot tell its user which
/// field to fix. Arm B of the 0.42 trial declared exactly this and got
/// <c>{"title":"Bad Request","status":400}</c> for three bad fields.
/// </remarks>
public class ValidationBodyDiagnosticTests
{
    private const string Problem = """
            Problem:
              type: object
              properties:
                title:
                  type: string
                status:
                  type: integer
                  format: int32
        """;

    private static string Spec(string schemas, string status = "400", string? second = null) =>
        $$"""
            openapi: "3.0.0"
            info:
              title: Depot
              version: "1.0.0"
            paths:
              /parts:
                post:
                  operationId: createPart
                  requestBody:
                    required: true
                    content:
                      application/json:
                        schema:
                          $ref: '#/components/schemas/Part'
                  responses:
                    '200':
                      description: Created
                    '{{status}}':
                      description: Refused
                      content:
                        application/json:
                          schema:
                            $ref: '#/components/schemas/Problem'
            {{second ?? ""}}
            components:
              schemas:
                Part:
                  type: object
                  properties:
                    sku:
                      type: string
                      minLength: 3
            {{schemas}}
            """;

    private const string SecondOperation = """
          /parts/{sku}:
            get:
              operationId: getPart
              parameters:
                - name: sku
                  in: path
                  required: true
                  schema:
                    type: string
              responses:
                '200':
                  description: Found
                '400':
                  description: Refused
                  content:
                    application/json:
                      schema:
                        $ref: '#/components/schemas/Problem'
        """;

    private static SpecDiagnostics.Problem[] Found(string yaml)
    {
        var model = OpenApiSpecParser.Parse(yaml, "depot", CancellationToken.None);

        Assert.NotNull(model);

        return SpecDiagnostics
            .Find(model!, "HOAT")
            .Where(problem => problem.Code == "HOAT039")
            .ToArray();
    }

    [VerifyTest]
    public void AProblemWithNowhereForTheFieldErrorsIsReported()
    {
        var problem = Assert.Single(Found(Spec(Problem)));

        Assert.False(problem.Fatal);
        Assert.Contains("'Problem'", problem.Message);
        Assert.Contains("createPart", problem.Message);
        Assert.Contains("400", problem.Message);
    }

    /// <summary>One report per schema and status, naming every operation that declares it.</summary>
    [VerifyTest]
    public void EveryOperationDeclaringTheBodyIsNamedOnce()
    {
        var problem = Assert.Single(Found(Spec(Problem, second: SecondOperation)));

        Assert.Contains("createPart, getPart", problem.Message);
    }

    [VerifyTest]
    public void ADeclared422IsTheStatusChecked()
    {
        Assert.Contains("422", Assert.Single(Found(Spec(Problem, status: "422"))).Message);
    }

    /// <summary>ASP.NET Core's <c>ValidationProblemDetails</c> shape carries them.</summary>
    [VerifyTest]
    public void AnErrorsMapIsNotReported()
    {
        Assert.Empty(
            Found(
                Spec(
                    Problem
                        + """

                                errors:
                                  type: object
                                  additionalProperties:
                                    type: array
                                    items:
                                      type: string
                        """
                )
            )
        );
    }

    [VerifyTest]
    public void ADetailIsNotReported()
    {
        Assert.Empty(
            Found(
                Spec(
                    Problem
                        + """

                                detail:
                                  type: string
                        """
                )
            )
        );
    }

    /// <summary>A body declared at another status is not where validation failures answer.</summary>
    [VerifyTest]
    public void ABodyAtAnotherStatusIsNotReported()
    {
        Assert.Empty(Found(Spec(Problem, status: "404")));
    }
}
