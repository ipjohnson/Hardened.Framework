using DependencyModules.xUnit.Attributes;
using Hardened.Web.Testing;
using Xunit;

namespace Hardened.IntegrationTests.AzureHttp.Worker.Tests;

/// <summary>
/// A percent-encoded path through the HTTP trigger, bound from the <c>path</c> value the Functions
/// host matched.
/// </summary>
/// <remarks>
/// The host matches its route against ASP.NET Core's decoded path, so the value is decoded by
/// Kestrel's rule and a <c>%2F</c> stays as written. The worker is handed nothing that holds the
/// path as the client sent it, so unlike Kestrel a token holding <c>%2F</c> binds <c>a%2Fb</c>.
/// Only this rung has these tests, because the pipeline rung answers the request target and binds
/// <c>a/b</c>.
/// </remarks>
public class EncodedPathTests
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
    public async Task AnEscapedSeparatorStaysEscaped(ITestWebApp app)
    {
        Assert.Equal("a%2Fb", await Get(app, "/notices/a%2Fb/dismiss"));
    }

    [ModuleTest]
    public async Task AnEscapedPercentSignIsDecodedOnce(ITestWebApp app)
    {
        Assert.Equal("a%2Fb", await Get(app, "/notices/a%252Fb/dismiss"));
    }

    [ModuleTest]
    public async Task ALiteralWithANonAsciiCharacterMatchesItsEncodedRequest(ITestWebApp app)
    {
        Assert.Equal("literal: crème", await Get(app, "/notices/cr%C3%A8me"));
    }
}
