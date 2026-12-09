using Hardened.Web.Testing;
using Xunit;

namespace Hardened.IntegrationTests.LambdaHttp.SUT.Tests;

/// <summary>
/// A percent-encoded path through an HTTP API, answering what a deployed HTTP API answers.
/// </summary>
/// <remarks>
/// The test host decodes the path the way API Gateway does before it puts it in <c>rawPath</c>,
/// under an <c>execute-api</c> host. API Gateway decodes it twice and decodes <c>%2F</c> too, so a
/// token cannot hold a <c>/</c> and a few requests answer what they would not answer on Kestrel.
/// <c>FunctionUrlEncodedPathTests</c> sends the same requests through a function URL.
/// </remarks>
public class EncodedPathTests
{
    private static async Task<string> Notice(ITestWebApp app, string encoded)
    {
        var response = await app.Get("/notices/" + encoded);

        Assert.Equal(200, response.StatusCode);

        return response.Deserialize<string>()!;
    }

    [VerifyTest]
    public async Task AMultiByteCharacterBindsDecoded(ITestWebApp app)
    {
        Assert.Equal("café", await Notice(app, "caf%C3%A9"));
    }

    [VerifyTest]
    public async Task AnEscapedSpaceBindsAsASpace(ITestWebApp app)
    {
        Assert.Equal("a b", await Notice(app, "a%20b"));
    }

    /// <summary>
    /// API Gateway turns <c>%2F</c> into <c>/</c>, so the token is two segments and nothing
    /// matches.
    /// </summary>
    [VerifyTest]
    public async Task AnEscapedSeparatorIsTwoSegments(ITestWebApp app)
    {
        var response = await app.Get("/notices/a%2Fb/dismiss");

        Assert.Equal(404, response.StatusCode);
    }

    /// <summary>
    /// Decoded twice, so <c>%252F</c> is a <c>/</c> as well.
    /// </summary>
    [VerifyTest]
    public async Task AnEscapedPercentSignBeforeASeparatorIsTwoSegments(ITestWebApp app)
    {
        var response = await app.Get("/notices/a%252Fb/dismiss");

        Assert.Equal(404, response.StatusCode);
    }

    [VerifyTest]
    public async Task ADoublyEscapedSpaceBindsAsASpace(ITestWebApp app)
    {
        Assert.Equal("a b", await Notice(app, "a%2520b"));
    }

    [VerifyTest]
    public async Task AnEscapedQuestionMarkEndsThePath(ITestWebApp app)
    {
        Assert.Equal("a", await Notice(app, "a%3Fb"));
    }

    /// <summary>
    /// The first decode leaves <c>%do</c>, which the second cannot decode, and API Gateway answers
    /// 400 without invoking the function.
    /// </summary>
    [VerifyTest]
    public async Task AnEscapedPercentSignBeforeTextThatIsNotHexIsABadRequest(ITestWebApp app)
    {
        var response = await app.Get("/notices/percent%25done");

        Assert.Equal(400, response.StatusCode);
    }

    [VerifyTest]
    public async Task ADoubledSeparatorCollapses(ITestWebApp app)
    {
        Assert.Equal("a", await Notice(app, "/a"));
    }

    [VerifyTest]
    public async Task ALiteralWithASpaceMatchesItsEncodedRequest(ITestWebApp app)
    {
        Assert.Equal("literal: menu du jour", await Notice(app, "menu%20du%20jour"));
    }

    [VerifyTest]
    public async Task ALiteralWithANonAsciiCharacterMatchesItsEncodedRequest(ITestWebApp app)
    {
        Assert.Equal("literal: crème", await Notice(app, "cr%C3%A8me"));
    }
}
