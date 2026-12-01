using DependencyModules.xUnit.Attributes;
using Hardened.Aws.Lambda.Testing;
using Hardened.Web.Testing;
using Xunit;

namespace Hardened.IntegrationTests.LambdaHttp.SUT.Tests;

/// <summary>
/// A percent-encoded path through a function URL, answering what the same request answers on
/// Kestrel.
/// </summary>
/// <remarks>
/// The test host sends the path in <c>rawPath</c> as the test wrote it, under a function URL's
/// host, which is what a function URL delivers. The adapter decodes it before routing, and reads a
/// token holding <c>%2F</c> from <c>rawPath</c>.
/// </remarks>
[LambdaWebTesting(FrontDoor = LambdaFrontDoor.FunctionUrl)]
public class FunctionUrlEncodedPathTests
{
    private static async Task<string> Get(ITestWebApp app, string path)
    {
        var response = await app.Get(path);

        Assert.Equal(200, response.StatusCode);

        return response.Deserialize<string>()!;
    }

    [ModuleTest]
    public async Task AMultiByteCharacterBindsDecoded(ITestWebApp app)
    {
        Assert.Equal("café", await Get(app, "/notices/caf%C3%A9"));
    }

    [ModuleTest]
    public async Task AnEscapedSpaceBindsAsASpace(ITestWebApp app)
    {
        Assert.Equal("a b", await Get(app, "/notices/a%20b"));
    }

    [ModuleTest]
    public async Task AnEscapedSeparatorBindsAsASeparator(ITestWebApp app)
    {
        Assert.Equal("a/b", await Get(app, "/notices/a%2Fb/dismiss"));
    }

    [ModuleTest]
    public async Task AnEscapedSeparatorInTheLastSegmentBindsAsASeparator(ITestWebApp app)
    {
        Assert.Equal("a/b", await Get(app, "/notices/a%2Fb"));
    }

    [ModuleTest]
    public async Task AnEscapedPercentSignBindsAsAPercentSign(ITestWebApp app)
    {
        Assert.Equal("a%2Fb", await Get(app, "/notices/a%252Fb/dismiss"));
    }

    [ModuleTest]
    public async Task AnEscapedPercentSignBeforeTextThatIsNotHexBindsAsAPercentSign(ITestWebApp app)
    {
        Assert.Equal("percent%done", await Get(app, "/notices/percent%25done"));
    }

    [ModuleTest]
    public async Task ALiteralWithASpaceMatchesItsEncodedRequest(ITestWebApp app)
    {
        Assert.Equal("literal: menu du jour", await Get(app, "/notices/menu%20du%20jour"));
    }

    [ModuleTest]
    public async Task ALiteralWithANonAsciiCharacterMatchesItsEncodedRequest(ITestWebApp app)
    {
        Assert.Equal("literal: crème", await Get(app, "/notices/cr%C3%A8me"));
    }
}
