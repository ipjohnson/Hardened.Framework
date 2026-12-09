using System.Text.Json;
using Hardened.Requests.Testing;
using Hardened.Web.Runtime.Responses;

namespace Hardened.IntegrationTests.OpenApi.SUT.Tests;

/// <summary>
/// Authorization a description declared, over a real request.
/// </summary>
/// <remarks>
/// <para>
/// Neither handler carries an authorization attribute and this application registers no
/// authorization of its own. Everything guarding these routes came from <c>security</c> in the
/// document, which is the whole claim: a described requirement reaches the pipeline and refuses.
/// </para>
/// <para>
/// <b>No opt-in was needed.</b> <c>AuthorizationFilterProvider</c>'s <c>requireAuthorization</c> flag
/// decides what happens to a handler that declares <em>nothing</em>; a handler that declares
/// something is guarded either way. So a contract that names a scope protects its route on the next
/// build, rather than on the next time somebody remembers to turn a posture on.
/// </para>
/// </remarks>
public class DescribedSecurityTests
{
    /// <summary>
    /// A scope in the description refuses a caller who holds nothing.
    /// </summary>
    [VerifyTest]
    public async Task ADescribedScopeRefusesAnAnonymousCaller(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/secured/scoped");

        Assert.Equal(401, response.StatusCode);
    }

    /// <summary>
    /// An alternative that carries no scopes still refuses one - the case that would have been open
    /// to everybody had an empty scope array been read as "requires nothing".
    /// </summary>
    /// <remarks>
    /// The document offers two ways in: an OAuth token carrying <c>pets:read</c>, or an API key.
    /// Neither is "nobody", so the OR must not be satisfied by an anonymous caller. Reading the
    /// unscoped alternative as the absence of a requirement would have made this route public while
    /// its description said otherwise.
    /// </remarks>
    [VerifyTest]
    public async Task AnUnscopedAlternativeStillRefusesAnAnonymousCaller(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/secured/either");

        Assert.Equal(401, response.StatusCode);
    }

    /// <summary>
    /// The refusal answers the body the operation declared for that status.
    /// </summary>
    /// <remarks>
    /// <para>
    /// <c>securedEither</c> declares its 401 as a <c>Problem</c>. The refusal comes from
    /// <c>AuthorizationFilter</c> rather than from the handler, so the exception carries no body it
    /// could have written - and the converter answered its generic <c>ErrorModel</c>:
    /// <c>{"type":"AuthorizationException",…}</c>, an undescribed shape at a described status. A
    /// client generated from the same document has a typed branch for <c>Problem</c> and none for
    /// that, so it fails to read its own service's refusal.
    /// </para>
    /// <para>
    /// The instance is the one the build generated from the schema, holding the status and its
    /// reason phrase and nothing about the request - the same instances a null return writes.
    /// </para>
    /// </remarks>
    [VerifyTest]
    public async Task ADeclaredRefusalAnswersTheDeclaredBody(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/secured/either");

        Assert.Equal(401, response.StatusCode);

        response.Body.Position = 0;

        using var document = await JsonDocument.ParseAsync(response.Body);

        Assert.Equal(401, document.RootElement.GetProperty("status").GetInt32());
        Assert.Equal("Unauthorized", document.RootElement.GetProperty("title").GetString());

        // The generic body's members, which the document never described for this status.
        Assert.False(document.RootElement.TryGetProperty("message", out _));
    }

    /// <summary>
    /// And an operation that declares no body for its 401 keeps the generic one.
    /// </summary>
    /// <remarks>
    /// The control on the rule above. <c>securedScoped</c> declares no 401 of its own, so the
    /// document publishes the framework's <c>ErrorModel</c> for it and the refusal has to keep
    /// sending that.
    /// </remarks>
    [VerifyTest]
    public async Task ARefusalWithNoDeclaredBodyKeepsTheGenericOne(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/secured/scoped");

        Assert.Equal(401, response.StatusCode);

        response.Body.Position = 0;

        using var document = await JsonDocument.ParseAsync(response.Body);

        Assert.Equal(
            "urn:hardened:problem:unauthorized",
            document.RootElement.GetProperty("type").GetString()
        );
    }

    /// <summary>
    /// A route the description declares public is left alone, and answers.
    /// </summary>
    /// <remarks>
    /// <c>listStores</c> declares <c>security: []</c>. That derives no requirement rather than
    /// deriving <c>[AllowAnonymous]</c> - a described requirement is conjoined with what the handler
    /// declared, so it may narrow a route and must never open one - and with nothing else guarding
    /// this application the route answers.
    /// </remarks>
    [VerifyTest]
    public async Task ARouteDeclaredPublicIsNotGuarded(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/stores");

        response.StatusCode.Should().BeInRange(200, 299);
    }

    /// <summary>
    /// A route the description says nothing about is untouched.
    /// </summary>
    [VerifyTest]
    public async Task ARouteWithNoDeclaredSecurityIsNotGuarded(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/pets");

        response.StatusCode.Should().BeInRange(200, 299);
    }

    #region the caller, in a handler

    /// <summary>
    /// H-03. A specification-first handler implements a generated interface, so the code-first
    /// escape - an <c>IExecutionContext</c> parameter - does not exist, and nothing scoped exposed
    /// the caller. Ownership checks and grant-dependent filtering could not be written without
    /// hand-rolled plumbing, and both spec-first arms of the trial invented the same bridge
    /// independently. <c>ICurrentCaller</c> is that bridge, shipped and injected by constructor.
    /// </summary>
    [VerifyTest]
    public async Task AHandlerReadsTheCallerAndAdmitsTheOwner(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get(
            "/secured/owned/integration-test",
            Holding("pets:read")
        );

        Assert.Equal(200, response.StatusCode);
    }

    /// <summary>
    /// The refusal the contract cannot express. Both requests hold the grant the description asks
    /// for and pass authorization; only the handler can tell which of them owns the row.
    /// </summary>
    [VerifyTest]
    public async Task AHandlerReadsTheCallerAndRefusesSomebodyElse(ITestWebApp testWebApp)
    {
        var response = await testWebApp.Get("/secured/owned/somebody-else", Holding("pets:read"));

        Assert.Equal(403, response.StatusCode);
    }

    /// <summary>
    /// Present on every request, empty where nothing authenticated - so a handler reads the same
    /// shape either way and never checks for null. Authorization refuses this one first, which is
    /// the arrangement: what a caller may do is judged before the handler runs.
    /// </summary>
    [VerifyTest]
    public async Task AnAnonymousRequestIsRefusedBeforeTheHandlerReadsAnything(
        ITestWebApp testWebApp
    )
    {
        var response = await testWebApp.Get("/secured/owned/integration-test");

        Assert.Equal(401, response.StatusCode);
    }

    private static Action<TestWebRequest> Holding(string grants) =>
        request => request.Headers[TestGrantsPrincipalSource.GrantsHeader] = grants;

    #endregion
}
