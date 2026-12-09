using Hardened.IntegrationTests.WebApp.SUT.Client;
using Hardened.IntegrationTests.WebApp.SUT.Services;
using Hardened.Web.Runtime.Responses;
using Microsoft.Kiota.Abstractions;
using VerificationGlue.Mocks;
using ClientModels = Hardened.IntegrationTests.WebApp.SUT.Client.Models;

namespace Hardened.IntegrationTests.WebApp.SUT.Tests.Transport;

/// <summary>
/// The Kiota-generated client, driven through the real pipeline with no socket.
/// </summary>
/// <remarks>
/// <see cref="WebAppClient"/> is generated at build time, by Hardened.IntegrationTests.WebApp.SUT.Client,
/// from openapi/Application.json - the file <c>ExportedDocumentTests</c> holds byte-identical to
/// the document the application serves. So these tests hold the whole chain: the document the
/// export writes is one a generator reads, the members it generates are the routes the application
/// serves, and bodies, statuses and refusals round-trip through the transport. The client is a test
/// parameter, built by the route <c>[assembly: KiotaTesting]</c> names in Bootstrap.cs, with no
/// factory in this project. What the client does not surface - the status it did not throw on - is
/// read from <see cref="LastResponse"/> here; <see cref="KiotaReturnsTests"/> asserts the same
/// answers as response types instead.
/// </remarks>
public class GeneratedClientTests
{
    [VerifyTest]
    public async Task APathParameterReachesTheHandler(
        WebAppClient client,
        CancellationToken cancellationToken
    )
    {
        var answer = await client.Verbs.Item["42"].GetAsync(cancellationToken: cancellationToken);

        Assert.Equal("got:42", answer);
    }

    [VerifyTest]
    public async Task ABodyIsSerializedAndTheAnswerDeserialized(
        WebAppClient client,
        CancellationToken cancellationToken
    )
    {
        var sum = await client.Int.Add.PostAsync(
            new ClientModels.MathAddModel { Values = [1, 2, 3] },
            cancellationToken: cancellationToken
        );

        Assert.Equal(6, sum);
    }

    /// <summary>One path, three verbs, and a query parameter on the fourth: each reaches its own handler.</summary>
    [VerifyTest]
    public async Task EachVerbReachesItsOwnHandler(
        WebAppClient client,
        CancellationToken cancellationToken
    )
    {
        var token = cancellationToken;

        var deleted = await client.Verbs.Item["7"].DeleteAsync(cancellationToken: token);
        var patched = await client
            .Verbs.Item["7"]
            .PatchAsync(
                new ClientModels.MathAddModel { Values = [1, 2] },
                cancellationToken: token
            );
        var byQuery = await client.Verbs.Item.DeleteAsync(
            request => request.QueryParameters.Name = "stale",
            token
        );

        Assert.Equal("deleted:7", deleted);
        Assert.Equal("patched:7:1,2", patched);
        Assert.Equal("deleted:stale", byQuery);
    }

    /// <summary>
    /// The client does not surface a success status; the transport keeps it for the test.
    /// </summary>
    [VerifyTest]
    public async Task ADeclaredStatusIsReadFromLastResponse(
        WebAppClient client,
        CancellationToken cancellationToken
    )
    {
        var created = await client.Verbs.Created.PostAsync(cancellationToken: cancellationToken);

        Assert.Equal("created", created);
        Assert.Equal(201, LastResponse.Status);

        await client.Verbs.Emptied.DeleteAsync(cancellationToken: cancellationToken);

        Assert.Equal(204, LastResponse.Status);
    }

    [VerifyTest]
    public async Task AnEnumComesBackAsTheGeneratedMember(
        WebAppClient client,
        CancellationToken cancellationToken
    )
    {
        var ticket = await client.EnumVocabulary.Ticket.GetAsync(
            cancellationToken: cancellationToken
        );

        Assert.Equal("Ship it", ticket!.Title);
        Assert.Equal(ClientModels.Priority.InProgress, ticket.Priority);
    }

    /// <summary>
    /// [Throws&lt;RequestValidationError&gt;(422)] on the handler put the 422 and its body in the
    /// document, so Kiota generated a typed exception for it, and the refusal arrives as that type
    /// carrying the errors the filter wrote.
    /// </summary>
    [VerifyTest]
    public async Task ADeclaredRefusalIsTheTypedExceptionTheDocumentPromised(
        WebAppClient client,
        CancellationToken cancellationToken
    )
    {
        var refusal = await Assert.ThrowsAsync<ClientModels.RequestValidationError>(() =>
            client.Registration.Declared422.PostAsync(
                new ClientModels.RegistrationModel { Name = "too young", Age = 5 },
                cancellationToken: cancellationToken
            )
        );

        Assert.Equal(422, refusal.ResponseStatusCode);
        Assert.Contains(
            refusal.Errors!,
            error => error.Field!.EndsWith("age", StringComparison.OrdinalIgnoreCase)
        );
    }

    /// <summary>The undeclared route answers the same body as a 400; the document says so, and the type follows.</summary>
    [VerifyTest]
    public async Task TheDefaultRefusalIsTypedToo(
        WebAppClient client,
        CancellationToken cancellationToken
    )
    {
        var refusal = await Assert.ThrowsAsync<ClientModels.RequestValidationError>(() =>
            client.Registration.PostAsync(
                new ClientModels.RegistrationModel { Name = "too young", Age = 5 },
                cancellationToken: cancellationToken
            )
        );

        Assert.Equal(400, refusal.ResponseStatusCode);
    }

    /// <summary>
    /// A refusal the document does not declare has no type to be: Kiota's base exception, with the
    /// status on it.
    /// </summary>
    /// <remarks>
    /// <c>/errors/bad-request</c>, whose handler throws a 400 its document entry does not list. It
    /// was <c>/authorization/pets-unstated</c>, until a guarded operation published its 401 whether
    /// or not it named a scheme.
    /// </remarks>
    [VerifyTest]
    public async Task AnUndeclaredRefusalIsABareApiException(
        WebAppClient client,
        CancellationToken cancellationToken
    )
    {
        var refusal = await Assert.ThrowsAsync<ApiException>(() =>
            client.Errors.BadRequest.GetAsync(cancellationToken: cancellationToken)
        );

        Assert.Equal(typeof(ApiException), refusal.GetType());
        Assert.Equal(400, refusal.ResponseStatusCode);
    }

    /// <summary>
    /// The other side of it: an operation naming a scheme publishes the 401 enforcing it, so the
    /// refusal arrives as the generated envelope rather than as a status with nothing on it.
    /// </summary>
    [VerifyTest]
    public async Task AnAuthenticationRefusalIsTypedWhereTheOperationNamesAScheme(
        [Anonymous] WebAppClient nobody,
        CancellationToken cancellationToken
    )
    {
        var refusal = await Assert.ThrowsAsync<ClientModels.ErrorModel>(() =>
            nobody.Authorization.Pets.GetAsync(cancellationToken: cancellationToken)
        );

        Assert.Equal(401, refusal.ResponseStatusCode);
    }

    [VerifyTest]
    [Grants("pets:read")]
    public async Task TheCredentialInScopeReachesAGuardedHandler(
        WebAppClient client,
        CancellationToken cancellationToken
    )
    {
        var pets = await client.Authorization.Pets.GetAsync(cancellationToken: cancellationToken);

        Assert.NotNull(pets);
        Assert.Equal(200, LastResponse.Status);
    }

    /// <summary>Three parameters of the generated type with three credentials: three instances, three answers.</summary>
    /// <remarks>
    /// Both refusals arrive as the generated <c>ErrorModel</c> rather than as Kiota's base
    /// exception, which is what publishing them buys: the document says an authorization attribute
    /// can answer 403 with that envelope, and the operation's security requirement says it can
    /// answer 401 with the same one. The 401 was bare until this operation named a scheme.
    /// </remarks>
    [VerifyTest]
    public async Task ThreeGeneratedClientsCarryThreeCredentials(
        [Grants("pets:read")] WebAppClient reader,
        [Anonymous] WebAppClient nobody,
        [Grants("pets:write")] WebAppClient writer,
        CancellationToken cancellationToken
    )
    {
        var token = cancellationToken;

        var pets = await reader.Authorization.Pets.GetAsync(cancellationToken: token);
        var refused = await Assert.ThrowsAsync<ClientModels.ErrorModel>(() =>
            nobody.Authorization.Pets.GetAsync(cancellationToken: token)
        );
        var forbidden = await Assert.ThrowsAsync<ClientModels.ErrorModel>(() =>
            writer.Authorization.Pets.GetAsync(cancellationToken: token)
        );

        Assert.NotNull(pets);
        Assert.Equal(401, refused.ResponseStatusCode);
        Assert.Equal(403, forbidden.ResponseStatusCode);
        Assert.NotSame(reader, nobody);
    }

    /// <summary>
    /// The refusal a guard answers is a typed case in the generated client, with the envelope the
    /// pipeline actually sends. Before a declared filter contributed its status to the document,
    /// this was Kiota's base exception carrying a number and nothing else.
    /// </summary>
    [VerifyTest]
    [Grants("pets:write")]
    public async Task ADeclaredRefusalIsATypedErrorInTheGeneratedClient(
        WebAppClient client,
        CancellationToken cancellationToken
    )
    {
        var forbidden = await Assert.ThrowsAsync<ClientModels.ErrorModel>(() =>
            client.Authorization.Pets.GetAsync(cancellationToken: cancellationToken)
        );

        Assert.Equal(403, forbidden.ResponseStatusCode);
        Assert.Equal("This request is not permitted.", forbidden.Detail);
    }

    /// <summary>
    /// The mock is registered into the graph the handler resolves from, so the generated client
    /// reaches it exactly as <c>app.Post</c> does.
    /// </summary>
    [VerifyTest]
    public async Task AMockIsVisibleToAHandlerReachedThroughTheGeneratedClient(
        WebAppClient client,
        [Mock] IMathService<int> mathService,
        CancellationToken cancellationToken
    )
    {
        mathService.Add(Arg.Any<int[]>()).Returns(100);

        var sum = await client.Int.Add.PostAsync(
            new ClientModels.MathAddModel { Values = [1, 2] },
            cancellationToken: cancellationToken
        );

        Assert.Equal(100, sum);
    }

    [VerifyTest]
    public async Task TheHarnessAndTheGeneratedClientDriveOnePipeline(
        ITestWebApp app,
        WebAppClient client,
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
        var viaClient = await client.Int.Add.PostAsync(
            new ClientModels.MathAddModel { Values = [10, 20, 30] },
            cancellationToken: cancellationToken
        );

        direct.Assert.Ok();

        Assert.Equal(direct.Deserialize<int>(), viaClient);
    }
}
