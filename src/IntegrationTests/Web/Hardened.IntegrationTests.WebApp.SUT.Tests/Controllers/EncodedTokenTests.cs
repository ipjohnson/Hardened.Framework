using Hardened.Web.AspNetCore.Runtime;
using Hardened.Web.Kestrel.Runtime;
using Hardened.Web.Runtime.Responses;

namespace Hardened.IntegrationTests.WebApp.SUT.Tests.Controllers;

/// <summary>
/// A token's value is the client's text for it, percent-decoded once, on every host.
/// </summary>
/// <remarks>
/// <para>
/// Kestrel decodes every escape in a path except <c>%2F</c>, so <c>a%2Fb</c> and <c>a%252Fb</c>
/// arrive with the same <c>Path</c>. Routing reads the request target to tell them apart, and
/// these rows hold the harness, Kestrel and ASP.NET Core to the same answers.
/// </para>
/// <para>
/// A catch-all is the exception. It binds what <c>Path</c> gives it, because the link generator
/// writes one unescaped and static content reads the path by the same rule.
/// </para>
/// </remarks>
public class EncodedTokenTests
{
    [VerifyTest]
    public Task ThroughTheHarness(ITestWebApp app) => EveryRow(app);

    [VerifyTest]
    [KestrelRuntime]
    public Task OverKestrel(ITestWebApp app) => EveryRow(app);

    [VerifyTest]
    [AspNetCoreRuntime]
    public Task ThroughAspNetCore(ITestWebApp app) => EveryRow(app);

    /// <summary>
    /// <c>LinkGenerator</c> escapes a string token with <c>Uri.EscapeDataString</c>, so the link
    /// for <c>a/b</c> carries <c>%2F</c> and the link for <c>a%2Fb</c> carries <c>%252F</c>. Each
    /// reaches its handler with the value it was built from.
    /// </summary>
    [VerifyTest]
    public Task ALinkReachesItsHandlerWithTheValueItWasBuiltFrom(ITestWebApp app) =>
        LinksRoundTrip(app);

    [VerifyTest]
    [KestrelRuntime]
    public Task ALinkReachesItsHandlerOverKestrel(ITestWebApp app) => LinksRoundTrip(app);

    private static async Task EveryRow(ITestWebApp app)
    {
        await Binds(app, "/notices/a%2Fb/dismiss", "a/b");
        await Binds(app, "/notices/a%2fb/dismiss", "a/b");
        await Binds(app, "/notices/a%252Fb/dismiss", "a%2Fb");
        await Binds(app, "/notices/a%25b/dismiss", "a%b");
        await Binds(app, "/notices/caf%C3%A9/dismiss", "café");

        // A token that shares its segment with a literal.
        await Binds(app, "/notices/a%2Fb.json", "a/b");
        await Binds(app, "/notices/a%252Fb.json", "a%2Fb");

        // Two tokens in one route, each read on its own.
        await Binds(app, "/binding/pair/a%2Fb/c%252Fd", "a/b:c%2Fd");

        // A catch-all binds what it binds today.
        await Binds(app, "/binding/files/a%2Fb/c", "a%2Fb/c");
        await Binds(app, "/binding/files/a%252Fb", "a%2Fb");
    }

    private static async Task LinksRoundTrip(ITestWebApp app)
    {
        var separator = Application.Routes.Notice.Dismiss("a/b");
        var escape = Application.Routes.Notice.Dismiss("a%2Fb");

        Assert.Equal("/notices/a%2Fb/dismiss", separator);
        Assert.Equal("/notices/a%252Fb/dismiss", escape);

        await Binds(app, separator, "a/b");
        await Binds(app, escape, "a%2Fb");
    }

    private static async Task Binds(ITestWebApp app, string path, string expected)
    {
        var response = await app.Get(path);

        Assert.True(response.StatusCode == 200, $"{path} answered {response.StatusCode}");
        Assert.Equal(expected, response.Deserialize<string>());
    }
}
