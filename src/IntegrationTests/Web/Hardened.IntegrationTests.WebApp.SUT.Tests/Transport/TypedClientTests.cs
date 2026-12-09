using System.Net;
using Hardened.IntegrationTests.WebApp.SUT.Models;
using Hardened.IntegrationTests.WebApp.SUT.Services;
using Hardened.Web.Runtime.Responses;
using VerificationGlue.Mocks;

namespace Hardened.IntegrationTests.WebApp.SUT.Tests.Transport;

/// <summary>
/// Typed clients as test parameters, built over the pipeline by convention or through a factory.
/// </summary>
public class TypedClientTests
{
    [VerifyTest]
    public async Task AClientWithAnHttpClientConstructorIsInjectedWithNoFactory(
        ProbeClient client,
        CancellationToken cancellationToken
    )
    {
        using var response = await client.Pets(cancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal("http://harness/", client.Http.BaseAddress!.ToString());
    }

    [VerifyTest]
    public async Task AClientWithAnotherConstructorIsInjectedThroughItsFactory(
        AdaptedClient client,
        CancellationToken cancellationToken
    )
    {
        using var response = await client.Pets(cancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    /// <summary>
    /// The factory, the two routes this assembly names and the constructor convention: a client
    /// none of them can build fails naming all of them, so the message says what to add.
    /// </summary>
    [VerifyTest]
    public void AClientWithNoRouteFailsNamingAllOfThem(ITestWebApp app)
    {
        var failure = Assert.Throws<InvalidOperationException>(() =>
            app.CreateClient<OrphanClient>()
        );

        Assert.Contains("ITestClientFactory<OrphanClient>", failure.Message);
        Assert.Contains("KiotaClientRoute, RefitClientRoute", failure.Message);
        Assert.Contains("exactly one HttpClient", failure.Message);
    }

    /// <summary>
    /// The mock is registered into the same graph the handler resolves from, so a client reaching
    /// the handler sees it, exactly as <c>app.Post</c> does.
    /// </summary>
    [VerifyTest]
    public async Task AMockIsVisibleToAHandlerReachedThroughAClient(
        ProbeClient client,
        [Mock] IMathService<int> mathService,
        CancellationToken cancellationToken
    )
    {
        mathService.Add(Arg.Any<int[]>()).Returns(100);

        var sum = await client.Add(
            new MathAddModel
            {
                Values = new List<int> { 1, 2 },
            },
            cancellationToken
        );

        Assert.Equal(100, sum);
    }

    [VerifyTest]
    public async Task TheHarnessAndAClientDriveOnePipeline(
        ITestWebApp app,
        ProbeClient client,
        CancellationToken cancellationToken
    )
    {
        var direct = await app.Post(
            new MathAddModel
            {
                Values = new List<int> { 10, 20, 30 },
            },
            "/int/add"
        );
        var viaClient = await client.Add(
            new MathAddModel
            {
                Values = new List<int> { 10, 20, 30 },
            },
            cancellationToken
        );

        direct.Assert.Ok();

        Assert.Equal(direct.Deserialize<int>(), viaClient);
    }
}
