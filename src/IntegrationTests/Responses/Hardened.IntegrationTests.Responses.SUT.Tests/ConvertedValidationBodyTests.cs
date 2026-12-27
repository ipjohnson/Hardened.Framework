using System.Text.Json;
using Hardened.IntegrationTests.Responses.SUT;

namespace Hardened.IntegrationTests.Responses.SUT.Tests;

/// <summary>
/// A replacement converter's validation body, on the wire and in the served document.
/// </summary>
/// <remarks>
/// <c>ValidationProblemConverter</c> replaces every validation body in this application and
/// declares it with <c>[ConvertsTo&lt;ValidationProblem&gt;(400)]</c>. Before the declaration
/// existed the document described the 400 as <c>RequestValidationError</c> whatever the converter
/// sent.
/// </remarks>
public class ConvertedValidationBodyTests
{
    private const string ProblemJson = "application/problem+json";

    private static async Task<JsonElement> Document(ITestWebApp app)
    {
        var response = await app.Get("/openapi.json");

        Assert.Equal(200, response.StatusCode);

        using var document = JsonDocument.Parse(await response.ReadTextAsync());

        return document.RootElement.Clone();
    }

    [VerifyTest]
    public async Task TheWireCarriesTheConvertersBodyAsAProblem(ITestWebApp app)
    {
        var response = await app.Get("/responses/not-a-number");

        Assert.Equal(400, response.StatusCode);
        Assert.StartsWith(ProblemJson, response.Headers["Content-Type"].ToString());

        using var body = JsonDocument.Parse(await response.ReadTextAsync());

        Assert.Equal(
            ValidationProblemConverter.ProblemType,
            body.RootElement.GetProperty("type").GetString()
        );
        Assert.Equal(
            "id",
            body.RootElement.GetProperty("errors")[0].GetProperty("field").GetString()
        );
    }

    [VerifyTest]
    public async Task TheDocumentDescribesTheFourHundredAsTheConvertersBody(ITestWebApp app)
    {
        var document = await Document(app);

        var content = document
            .GetProperty("paths")
            .GetProperty("/responses/{id}")
            .GetProperty("get")
            .GetProperty("responses")
            .GetProperty("400")
            .GetProperty("content");

        Assert.Equal([ProblemJson], content.EnumerateObject().Select(entry => entry.Name));
        Assert.Equal(
            "#/components/schemas/ValidationProblem",
            content.GetProperty(ProblemJson).GetProperty("schema").GetProperty("$ref").GetString()
        );

        var schemas = document.GetProperty("components").GetProperty("schemas");

        Assert.True(schemas.TryGetProperty("ValidationProblem", out var problem));
        Assert.True(problem.GetProperty("properties").TryGetProperty("errors", out _));
        Assert.False(schemas.TryGetProperty("RequestValidationError", out _));
    }
}
