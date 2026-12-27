using Hardened.Web.AspNetCore.Runtime;
using Hardened.Web.Kestrel.Runtime;

namespace Hardened.IntegrationTests.OpenApi.SUT.Tests;

/// <summary>
/// A query parameter's <c>default</c> in <c>paging.yaml</c> is what the handler receives when the
/// request leaves the parameter out, on every host.
/// </summary>
public class ParameterDefaultTests
{
    [VerifyTest]
    public Task ThroughTheHarness(ITestWebApp app) => EveryRow(app);

    [VerifyTest]
    [KestrelRuntime]
    public Task OverKestrel(ITestWebApp app) => EveryRow(app);

    [VerifyTest]
    [AspNetCoreRuntime]
    public Task ThroughAspNetCore(ITestWebApp app) => EveryRow(app);

    private static async Task EveryRow(ITestWebApp app)
    {
        await Receives(app, "/paging/tickets", 20);
        await Receives(app, "/paging/tickets?pageSize=", 20);
        await Receives(app, "/paging/tickets?pageSize=5", 5);

        // The same parameter, declared once under components/parameters.
        await Receives(app, "/paging/archived", 20);
        await Receives(app, "/paging/archived?pageSize=7", 7);
    }

    private static async Task Receives(ITestWebApp app, string path, int expected)
    {
        var response = await app.Get(path);

        response.Assert.Ok();
        response.Deserialize<TicketPage>()!.PageSize.Should().Be(expected);
    }
}
