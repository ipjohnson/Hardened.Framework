using System.Net;
using Hardened.Requests.Testing;
using Hardened.Web.Runtime.Responses;

namespace Hardened.IntegrationTests.WebApp.SUT.Tests.Transport;

/// <summary>
/// Credentials as attributes, through the real pipeline: the attribute in scope reaches a guarded
/// handler through <c>app.Get</c> and through a client, and nothing in scope refuses it.
/// </summary>
/// <remarks>
/// The class carries a grant so the method-level and parameter-level cases have something to
/// override. <see cref="AnonymousCredentialTests"/> next door carries none, and the two classes
/// run in parallel: a header leaking from one to the other would fail both.
/// </remarks>
[Grants("pets:read")]
public class CredentialTests
{
    [VerifyTest]
    public async Task TheClassGrantReachesAGuardedHandlerThroughTheHarness(ITestWebApp app)
    {
        var response = await app.Get("/authorization/pets");

        response.StatusCode.Should().BeInRange(200, 299);
    }

    [VerifyTest]
    public async Task TheClassGrantReachesAGuardedHandlerThroughAClient(
        ProbeClient client,
        CancellationToken cancellationToken
    )
    {
        using var response = await client.Pets(cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [VerifyTest]
    public async Task TheClassGrantReachesAGuardedHandlerThroughAnHttpClient(
        ITestWebApp app,
        CancellationToken cancellationToken
    )
    {
        using var client = app.CreateHttpClient();
        using var response = await client.GetAsync("/authorization/pets", cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>
    /// A claim reaches a policy that reads it, beside the class's grant, and names one tenant only.
    /// </summary>
    [VerifyTest]
    [Claim("tenant", "acme")]
    public async Task AClaimReachesAPolicyThatReadsIt(ITestWebApp app)
    {
        (await app.Get("/authorization/tenants/acme")).StatusCode.Should().BeInRange(200, 299);
        (await app.Get("/authorization/tenants/globex")).StatusCode.Should().Be(403);
    }

    [VerifyTest]
    public async Task WithoutTheClaimThePolicyRefuses(ITestWebApp app)
    {
        (await app.Get("/authorization/tenants/acme")).StatusCode.Should().Be(403);
    }

    /// <summary>
    /// A claim on a parameter reaches that client's requests, and a value with the header's own
    /// separators in it arrives whole.
    /// </summary>
    [VerifyTest]
    public async Task AClaimOnAParameterReachesItsRequests(
        [Claim("tenant", "a&b=c, d")] HttpClient client,
        CancellationToken cancellationToken
    )
    {
        using var response = await client.GetAsync(
            "/authorization/tenants/" + Uri.EscapeDataString("a&b=c, d"),
            cancellationToken
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    /// <summary>The method's grant replaces the class's, so the class's route is refused.</summary>
    [VerifyTest]
    [Grants("pets:write")]
    public async Task TheMethodGrantBeatsTheClassGrant(ITestWebApp app)
    {
        var response = await app.Get("/authorization/pets");

        response.StatusCode.Should().Be(403);
    }

    [VerifyTest]
    [Anonymous]
    public async Task AnonymousOnTheMethodCancelsTheClassGrant(ITestWebApp app)
    {
        var response = await app.Get("/authorization/pets");

        response.StatusCode.Should().Be(401);
    }

    /// <summary>
    /// Two parameters of one client type with two credentials: two instances, two answers.
    /// </summary>
    [VerifyTest]
    public async Task TwoParametersCarryTwoCredentials(
        ProbeClient reader,
        [Anonymous] ProbeClient nobody,
        [Grants("pets:write")] ProbeClient writer,
        CancellationToken cancellationToken
    )
    {
        using var read = await reader.Pets(cancellationToken);
        using var refused = await nobody.Pets(cancellationToken);
        using var forbidden = await writer.Pets(cancellationToken);

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, refused.StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, forbidden.StatusCode);
        Assert.NotSame(reader, nobody);
    }

    /// <summary>A grant on the harness parameter itself, for the one request that needs it.</summary>
    [VerifyTest]
    public async Task AGrantOnTheHarnessParameterAppliesToItsRequests(
        [Grants("pets:read", "pets:write")] ITestWebApp manager
    )
    {
        var response = await manager.Get("/authorization/pets-manage");

        response.StatusCode.Should().BeInRange(200, 299);
    }

    /// <summary>A header the test set in the configure callback is the test's, not the attribute's.</summary>
    [VerifyTest]
    public async Task AHeaderSetByTheTestBeatsTheAttribute(ITestWebApp app)
    {
        var response = await app.Get(
            "/authorization/pets",
            request => request.Headers[TestGrantsPrincipalSource.GrantsHeader] = "-"
        );

        response.StatusCode.Should().Be(403);
    }

    /// <summary>The credential decided inside the test, on a client built inside it.</summary>
    [VerifyTest]
    public async Task ACredentialComputedInTheTestBuildsAClientWithIt(
        ITestWebApp app,
        CancellationToken cancellationToken
    )
    {
        var writer = app.CreateClient<ProbeClient>(
            new TestCredential(new[] { "pets:read", "pets:write" })
        );

        using var response = await writer.Http.GetAsync(
            "/authorization/pets-manage",
            cancellationToken
        );

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}

/// <summary>
/// No attribute anywhere in scope: the application authenticates its own way, which here is the
/// same source reading a header the test sets by hand, and a request with no header is anonymous.
/// </summary>
public class AnonymousCredentialTests
{
    [VerifyTest]
    public async Task NoAttributeSendsNoCredential(ITestWebApp app)
    {
        var response = await app.Get("/authorization/pets");

        response.StatusCode.Should().Be(401);
    }

    [VerifyTest]
    public async Task TheApplicationsOwnSourceStillReadsAHeaderTheTestSets(ITestWebApp app)
    {
        var response = await app.Get(
            "/authorization/pets",
            request => request.Headers[TestGrantsPrincipalSource.GrantsHeader] = "pets:read"
        );

        response.StatusCode.Should().BeInRange(200, 299);
    }

    [VerifyTest]
    public async Task NoAttributeSendsNoCredentialThroughAClient(
        ProbeClient client,
        CancellationToken cancellationToken
    )
    {
        using var response = await client.Pets(cancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [VerifyTest]
    [Grants("pets:read")]
    public async Task AMethodGrantAppliesWithNoClassGrant(
        ProbeClient client,
        CancellationToken cancellationToken
    )
    {
        using var response = await client.Pets(cancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [VerifyTest]
    [Subject("pia")]
    public async Task ASubjectAloneIsAKnownCallerHoldingNothing(ITestWebApp app)
    {
        var response = await app.Get("/authorization/pets");

        // Authenticated, so the refusal is a 403 rather than a 401.
        response.StatusCode.Should().Be(403);
    }
}
