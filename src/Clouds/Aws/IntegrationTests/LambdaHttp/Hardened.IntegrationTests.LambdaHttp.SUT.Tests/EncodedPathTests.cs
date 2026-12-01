using DependencyModules.xUnit.Attributes;
using Hardened.Web.Testing;
using Xunit;

namespace Hardened.IntegrationTests.LambdaHttp.SUT.Tests;

/// <summary>
/// A percent-encoded path through a function URL, answering what the same request answers on
/// Kestrel.
/// </summary>
/// <remarks>
/// The test host sends the path in <c>rawPath</c> as the test wrote it, under a function URL's
/// host, which is what a function URL delivers. The adapter decodes it before routing.
/// </remarks>
public class EncodedPathTests
{
    private static async Task<string> Notice(ITestWebApp app, string encoded)
    {
        var response = await app.Get("/notices/" + encoded);

        Assert.Equal(200, response.StatusCode);

        return response.Deserialize<string>()!;
    }

    [ModuleTest]
    public async Task AMultiByteCharacterBindsDecoded(ITestWebApp app)
    {
        Assert.Equal("café", await Notice(app, "caf%C3%A9"));
    }

    [ModuleTest]
    public async Task AnEscapedSpaceBindsAsASpace(ITestWebApp app)
    {
        Assert.Equal("a b", await Notice(app, "a%20b"));
    }

    /// <summary>
    /// <c>Path</c> keeps <c>%2F</c>, and the token is read from the function URL's
    /// <c>rawPath</c>, as it is from the request target on Kestrel.
    /// </summary>
    [ModuleTest]
    public async Task AnEscapedSeparatorBindsAsASeparator(ITestWebApp app)
    {
        Assert.Equal("a/b", await Notice(app, "a%2Fb"));
    }

    [ModuleTest]
    public async Task AnEscapedPercentSignBindsAsAPercentSign(ITestWebApp app)
    {
        Assert.Equal("a%2Fb", await Notice(app, "a%252Fb"));
    }

    [ModuleTest]
    public async Task ALiteralWithASpaceMatchesItsEncodedRequest(ITestWebApp app)
    {
        Assert.Equal("literal: menu du jour", await Notice(app, "menu%20du%20jour"));
    }

    [ModuleTest]
    public async Task ALiteralWithANonAsciiCharacterMatchesItsEncodedRequest(ITestWebApp app)
    {
        Assert.Equal("literal: crème", await Notice(app, "cr%C3%A8me"));
    }
}
