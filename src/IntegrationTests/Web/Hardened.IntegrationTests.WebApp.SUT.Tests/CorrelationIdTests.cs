namespace Hardened.IntegrationTests.WebApp.SUT.Tests;

/// <summary>
/// The correlation id, end to end through a real application.
/// </summary>
/// <remarks>
/// Nothing in this application asks for any of it: the id is issued by the context, put in scope by
/// the request logger and returned by a filter the middleware service seeds itself. So what is under
/// test is largely that none of those need wiring up per host.
/// </remarks>
public class CorrelationIdTests
{
    private const string Header = "X-Correlation-Id";

    [VerifyTest]
    public async Task EveryResponseCarriesACorrelationId(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Request("GET", null, "/binding/path/42");

        Assert.False(string.IsNullOrEmpty(response.Headers[Header].ToString()));
    }

    /// <summary>
    /// Thirteen base64 characters, since this application has no collector attached and so no trace
    /// id to borrow. A traced deployment returns the 32-character trace id here instead.
    /// </summary>
    [VerifyTest]
    public async Task TheIdIsThirteenBase64Characters(ITestWebApp testWebApp)
    {
        const string digits = "-0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz";

        var response = await testWebApp.Request("GET", null, "/binding/path/42");

        var id = response.Headers[Header].ToString();

        Assert.Equal(13, id.Length);
        Assert.All(id, c => Assert.True(digits.Contains(c), $"'{c}' is not a base64 digit"));
    }

    /// <summary>Two requests are two ids, or it would group unrelated work together.</summary>
    [VerifyTest]
    public async Task TwoRequestsGetTwoIds(ITestWebApp testWebApp)
    {
        var first = await testWebApp.Request("GET", null, "/binding/path/42");
        var second = await testWebApp.Request("GET", null, "/binding/path/42");

        Assert.NotEqual(first.Headers[Header].ToString(), second.Headers[Header].ToString());
    }

    /// <summary>
    /// A request nothing routed still gets one. A 404 is a thing people ask about, and an id that
    /// only appears on successful responses is missing from every interesting case.
    /// </summary>
    [VerifyTest]
    public async Task AnUnroutedRequestStillCarriesAnId(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Request("GET", null, "/nothing/is/here");

        Assert.Equal(404, response.StatusCode);
        Assert.False(string.IsNullOrEmpty(response.Headers[Header].ToString()));
    }

    /// <summary>
    /// So does a refused verb. The header is set on the way in precisely so that a response
    /// produced without reaching a handler still carries it.
    /// </summary>
    [VerifyTest]
    public async Task A405StillCarriesAnId(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Request("PUT", null, "/binding/path/42");

        Assert.Equal(405, response.StatusCode);
        Assert.False(string.IsNullOrEmpty(response.Headers[Header].ToString()));
    }

    /// <summary>
    /// A caller's well-formed id is the request's id, so the client can find its request in the
    /// service's logs by the value it already logged.
    /// </summary>
    [VerifyTest]
    public async Task ACallersCorrelationIdComesBack(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Request(
            "GET",
            null,
            "/binding/path/42",
            request => request.Headers[Header] = "my-trace-123"
        );

        Assert.Equal("my-trace-123", response.Headers[Header].ToString());
    }

    /// <summary>
    /// A malformed id is replaced by an issued one. The id reaches every log line and a response
    /// header, so echoing it would let a client write into both.
    /// </summary>
    [VerifyTest]
    [Row("has space")]
    [Row("a,b")]
    [Row("<script>alert(1)</script>")]
    public async Task AMalformedCorrelationIdIsReplaced(string malformed, ITestWebApp testWebApp)
    {
        var response = await testWebApp.Request(
            "GET",
            null,
            "/binding/path/42",
            request => request.Headers[Header] = malformed
        );

        var id = response.Headers[Header].ToString();

        Assert.NotEqual(malformed, id);
        Assert.Equal(13, id.Length);
    }

    /// <summary>
    /// A well-formed <c>traceparent</c> names the caller's trace, and its trace id is used ahead of
    /// an <c>X-Correlation-Id</c>.
    /// </summary>
    [VerifyTest]
    public async Task ATraceparentsTraceIdComesBack(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Request(
            "GET",
            null,
            "/binding/path/42",
            request =>
            {
                request.Headers["traceparent"] =
                    "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01";
                request.Headers[Header] = "my-trace-123";
            }
        );

        Assert.Equal("4bf92f3577b34da6a3ce929d0e0e4736", response.Headers[Header].ToString());
    }
}
