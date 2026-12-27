using System.IO.Compression;
using System.Text.Json;
using Hardened.Web.Runtime.Responses;

namespace Hardened.IntegrationTests.OpenApi.ResponseModel.SUT.Tests;

/// <summary>
/// A contract that declares its validation status is answered at it.
/// </summary>
/// <remarks>
/// Arm C of the second trial declared <c>422</c> for its validation error; the build published
/// it and the service answered the stock 400, because the declared status was wired to nothing.
/// <c>/labels</c> POST is the same declaration here: its validation failures answer 422, the
/// operations declaring nothing keep their 400, and the published document carries the declared
/// 422 without a synthesized 400 beside it.
/// <para>
/// The body is the <c>Problem</c> the contract declares at 422, which is what the document
/// publishes there, rather than the framework's field-level envelope. A client generated from the
/// document reads the declared shape. The <c>Problem</c> has no <c>errors</c> member, so the field
/// errors are summarized in its <c>detail</c>.
/// </para>
/// </remarks>
public class DeclaredValidationStatusTests
{
    [VerifyTest]
    public async Task AValidationFailureAnswersTheDeclaredStatus(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Post(
            """{"name":""}""",
            "/labels",
            request => request.Headers["Content-Type"] = "application/json"
        );

        Assert.Equal(422, response.StatusCode);

        var problem = response.Deserialize<ProblemShape>();

        Assert.Equal(422, problem!.Status);
        Assert.Equal("Unprocessable Content", problem.Title);
        Assert.StartsWith("body.name: ", problem.Detail);
    }

    [VerifyTest]
    public async Task AValidRequestStillAnswersItsSuccess(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Post(
            """{"name":"aisle four"}""",
            "/labels",
            request => request.Headers["Content-Type"] = "application/json"
        );

        Assert.InRange(response.StatusCode, 200, 299);
    }

    /// <summary>
    /// The document carries the declared 422 and no synthesized 400 beside it: validation no
    /// longer produces a 400 on this operation, so publishing one would be the next untruth.
    /// </summary>
    [VerifyTest]
    public async Task TheDocumentCarriesTheDeclaredStatusAlone(ITestWebApp app)
    {
        var response = await app.Get("/openapi.json");

        response.Assert.Ok();
        response.Body.Position = 0;

        await using var gzip = new GZipStream(response.Body, CompressionMode.Decompress);

        var document = JsonDocument
            .Parse(await new StreamReader(gzip).ReadToEndAsync())
            .RootElement;

        var responses = document
            .GetProperty("paths")
            .GetProperty("/labels")
            .GetProperty("post")
            .GetProperty("responses");

        Assert.True(responses.TryGetProperty("422", out _));
        Assert.False(responses.TryGetProperty("400", out _));
    }

    private record ProblemShape(string? Title, int? Status, string? Detail);
}
