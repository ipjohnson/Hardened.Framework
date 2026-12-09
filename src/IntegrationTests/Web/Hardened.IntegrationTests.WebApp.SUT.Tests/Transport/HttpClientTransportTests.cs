using System.Net;
using Hardened.Requests.Runtime.Validation;
using Hardened.Web.Runtime.Responses;

namespace Hardened.IntegrationTests.WebApp.SUT.Tests.Transport;

/// <summary>
/// What the transport lets a test send that the harness could not: a body the deserializer
/// refuses, through an <see cref="HttpClient"/> and through <see cref="TestWebRequest.RawBody(string, string)"/>.
/// </summary>
public class HttpClientTransportTests
{
    [VerifyTest]
    public async Task MalformedJsonThroughAnHttpClientAnswersTheValidationStatus(
        ITestWebApp app,
        CancellationToken cancellationToken
    )
    {
        using var client = app.CreateHttpClient();
        using var content = new StringContent(
            "{\"name\":",
            System.Text.Encoding.UTF8,
            "application/json"
        );
        using var response = await client.PostAsync("/registration", content, cancellationToken);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Contains(
            "urn:hardened:problem:validation-failed",
            await response.Content.ReadAsStringAsync(cancellationToken)
        );
    }

    [VerifyTest]
    public async Task ARawBodyOnTheRequestAnswersTheValidationStatus(ITestWebApp app)
    {
        var response = await app.Post(
            new object(),
            "/registration",
            request => request.RawBody("{\"name\":")
        );

        response.Assert.BadRequest();
        Assert.Equal(
            "urn:hardened:problem:validation-failed",
            response.Deserialize<RequestValidationError>().Type
        );
    }

    [VerifyTest]
    public async Task ARawStringThroughRequestAnswersTheValidationStatus(ITestWebApp app)
    {
        var response = await app.Request("POST", "{\"name\":", "/registration");

        response.StatusCode.Should().Be(400);
    }

    /// <summary>
    /// The path the client sends, escapes and all, is decoded once and the same way as
    /// <c>app.Get</c>: <c>EncodedPathTests</c> holds the harness to Kestrel's table, and this holds
    /// the handler to the harness on the same rows.
    /// </summary>
    [VerifyTest]
    public async Task AnEncodedPathAnswersTheSameThroughTheHandlerAndTheHarness(
        ITestWebApp app,
        CancellationToken cancellationToken
    )
    {
        using var client = app.CreateHttpClient();

        foreach (
            var (encoded, expected) in new[]
            {
                ("%20", " "),
                ("caf%C3%A9", "caf\u00e9"),
                ("a%25b", "a%b"),
                ("a%2Fb", "a/b"),
                ("a%252Fb", "a%2Fb"),
                ("a+b", "a+b"),
            }
        )
        {
            var direct = await app.Get("/binding/path/" + encoded);

            using var response = await client.GetAsync(
                "/binding/path/" + encoded,
                cancellationToken
            );

            var viaHandler = System.Text.Json.JsonSerializer.Deserialize<string>(
                await response.Content.ReadAsStringAsync(cancellationToken)
            );

            Assert.Equal(expected, direct.Deserialize<string>());
            Assert.Equal(expected, viaHandler);
        }
    }
}
