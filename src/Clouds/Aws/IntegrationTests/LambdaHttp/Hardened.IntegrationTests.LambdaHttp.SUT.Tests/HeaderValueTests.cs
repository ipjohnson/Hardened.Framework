using Hardened.Requests.Abstract.Headers;
using Hardened.Web.Runtime.Headers;
using Hardened.Web.Testing;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Hardened.IntegrationTests.LambdaHttp.SUT.Tests;

/// <summary>
/// A header value holding a comma, sent through an HTTP API on payload format 2.0, binds as it does
/// on Kestrel.
/// </summary>
/// <remarks>
/// The event carries each header as one string. The adapter used to split every one at its commas,
/// so an HTTP-date bound as <c>Tue,01 Sep 2026 12:00:00 GMT</c> and <c>If-Modified-Since</c> never
/// matched.
/// </remarks>
public class HeaderValueTests
{
    private const string Date = "Tue, 01 Sep 2026 12:00:00 GMT";

    private static Action<TestWebRequest> Header(string name, string value) =>
        request => request.Headers[name] = new StringValues(value);

    [VerifyTest]
    public async Task AnIfModifiedSinceDateIsAnswered304(ITestWebApp app)
    {
        Assert.Equal(Date, HttpDate.Format(ConditionalController.UpdatedAt));

        var response = await app.Get(
            "/conditional/document",
            Header(KnownHeaders.IfModifiedSince, Date)
        );

        Assert.Equal(304, response.StatusCode);
        Assert.Equal(0, response.Body.Length);
    }

    [VerifyTest]
    public async Task AnEarlierIfModifiedSinceDateIsAnswered200(ITestWebApp app)
    {
        var response = await app.Get(
            "/conditional/document",
            Header(KnownHeaders.IfModifiedSince, "Mon, 31 Aug 2026 12:00:00 GMT")
        );

        Assert.Equal(200, response.StatusCode);
        Assert.Equal("document", response.Deserialize<string>());
    }

    [VerifyTest]
    public async Task ADateBindsToAStringWhole(ITestWebApp app)
    {
        var response = await app.Get("/headers/date", Header("X-Date", Date));

        Assert.Equal(200, response.StatusCode);
        Assert.Equal(Date, response.Deserialize<string>());
    }

    /// <summary>
    /// A list-typed parameter splits the value when it binds.
    /// </summary>
    [VerifyTest]
    public async Task AListHeaderSplitsWhenItBinds(ITestWebApp app)
    {
        var response = await app.Get("/headers/tags", Header("X-Tag", "red, green"));

        Assert.Equal(200, response.StatusCode);
        Assert.Equal("red|green", response.Deserialize<string>());
    }
}
