using Hardened.Requests.Testing;
using Hardened.Web.Runtime.Responses;

namespace Hardened.IntegrationTests.WebApp.SUT.Tests.Controllers;

/// <summary>
/// Authorization driven through the real pipeline.
///
/// <para>
/// Unit tests cover the filter, the fold and the challenge in isolation. What these confirm is the
/// wiring nothing else touches: that an attribute written on a handler reaches handler metadata at
/// all, that the startup service installs the provider, that the provider's filter lands in the
/// chain, and that a refusal becomes a status and a header on a real response.
/// </para>
/// </summary>
public class AuthorizationTests
{
    private static Action<TestWebRequest> Holding(string grants) =>
        request => request.Headers[TestGrantsPrincipalSource.GrantsHeader] = grants;

    #region public routes

    /// <summary>
    /// The default posture. Nothing has opted in, so a handler carrying no attribute is reachable
    /// exactly as it was before any of this existed.
    /// </summary>
    [VerifyTest]
    public async Task AHandlerWithNoAttributeIsStillPublic(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/authorization/unguarded");

        response.StatusCode.Should().BeInRange(200, 299);
    }

    [VerifyTest]
    public async Task AllowAnonymousIsReachableWithoutACredential(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/authorization/open");

        response.StatusCode.Should().BeInRange(200, 299);
    }

    #endregion

    #region refusals

    /// <summary>
    /// No credential at all is a 401, not a 403: the caller has not failed a permission check, it
    /// has not identified itself.
    /// </summary>
    [VerifyTest]
    public async Task AGuardedRouteRefusesAnAnonymousCallerWith401(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/authorization/pets");

        response.StatusCode.Should().Be(401);
    }

    /// <summary>
    /// RFC 6750 asks for the challenge, and it is the whole reason a status alone was not enough -
    /// it tells the client how to authenticate rather than only that it must.
    /// </summary>
    [VerifyTest]
    public async Task ARefusalCarriesAChallengeHeader(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/authorization/pets");

        Assert.True(response.Headers.TryGetValue("WWW-Authenticate", out var challenge));
        Assert.Contains("Bearer", challenge.ToString());
    }

    /// <summary>
    /// Authenticated but short of grants is a 403, and the challenge names what would have worked.
    /// </summary>
    [VerifyTest]
    public async Task AnAuthenticatedCallerShortOfGrantsIsForbidden(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/authorization/pets-manage", Holding("pets:read"));

        response.Assert.Forbidden();

        Assert.True(response.Headers.TryGetValue("WWW-Authenticate", out var challenge));
        Assert.Contains("insufficient_scope", challenge.ToString());
        Assert.Contains("pets:write", challenge.ToString());
    }

    #endregion

    #region admitted

    [VerifyTest]
    public async Task ACallerHoldingTheGrantIsAdmitted(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/authorization/pets", Holding("pets:read"));

        response.StatusCode.Should().BeInRange(200, 299);
    }

    /// <summary>
    /// Grants within one attribute are an and, so holding both admits the request.
    /// </summary>
    [VerifyTest]
    public async Task ACallerHoldingBothGrantsIsAdmitted(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get(
            "/authorization/pets-manage",
            Holding("pets:read pets:write")
        );

        response.StatusCode.Should().BeInRange(200, 299);
    }

    /// <summary>
    /// Stacked attributes conjoin, so the caller needs everything all of them named.
    /// </summary>
    [VerifyTest]
    public async Task StackedAttributesAdmitOnlyTheCallerHoldingEverything(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/authorization/stacked", Holding("pets:read admin:*"));

        response.StatusCode.Should().BeInRange(200, 299);
    }

    /// <summary>
    /// Holding what one of them named is not enough, which is the whole point: writing the second
    /// attribute restricted the route rather than opening it.
    /// </summary>
    [VerifyTest]
    public async Task StackedAttributesRefuseACallerHoldingOnlyOne(ITestWebApp testWebApp)
    {
        var viaPets = await testWebApp.Get("/authorization/stacked", Holding("pets:read"));
        var viaAdmin = await testWebApp.Get("/authorization/stacked", Holding("admin:*"));

        viaPets.StatusCode.Should().Be(403);
        viaAdmin.StatusCode.Should().Be(403);
    }

    /// <summary>
    /// An application's own attribute, deriving from <c>[AuthorizeGrants]</c>, guards its route.
    /// </summary>
    [VerifyTest]
    public async Task ADerivedAttributeGuardsItsRoute(ITestWebApp testWebApp)
    {
        var holding = await testWebApp.Get(
            "/authorization/derived",
            Holding("pets:read pets:write")
        );
        var lacking = await testWebApp.Get("/authorization/derived", Holding("pets:read"));

        holding.StatusCode.Should().BeInRange(200, 299);
        lacking.StatusCode.Should().Be(403);
    }

    #endregion

    /// <summary>
    /// The 0.41 trial's A-02: a handler declaring its own <c>Forbidden</c> was refused with the
    /// framework's <c>ErrorModel</c>, and the document published a <c>oneOf</c> of the two. The
    /// refusal is the declared problem.
    /// </summary>
    [VerifyTest]
    public async Task ARefusalOnAnOperationDeclaringItsOwn403AnswersIt(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get(
            "/authorization/declared-forbidden",
            Holding("pets:write")
        );

        Assert.Equal(403, response.StatusCode);
        Assert.StartsWith("application/problem+json", response.Headers["Content-Type"].ToString());
        Assert.Contains("urn:hardened:problem:forbidden", await response.ReadTextAsync());
    }
}
