using System.IO.Compression;
using System.Net;
using System.Text;
using Hardened.Web.Runtime.Responses;
using Microsoft.Extensions.DependencyInjection;

namespace Hardened.IntegrationTests.WebApp.SUT.Tests.Transport;

/// <summary>
/// The response the pipeline answered last in this test, whichever door it went out of.
/// </summary>
/// <remarks>
/// This class and <see cref="LastResponseIsolationTests"/> run in parallel and read their own
/// answers, which is the confirmation the design asked for: VerificationGlue's
/// <c>TestContext.Current</c> is in place around the harness's startup and the test body.
/// </remarks>
public class LastResponseTests
{
    [VerifyTest]
    public async Task AfterAClientCallItReportsWhatThePipelineAnswered(
        ProbeClient client,
        CancellationToken cancellationToken
    )
    {
        using var response = await client.Pets(cancellationToken);

        Assert.Equal(401, LastResponse.Status);
        Assert.True(LastResponse.Headers.ContainsKey("WWW-Authenticate"));
        Assert.Equal((int)response.StatusCode, LastResponse.Status);
    }

    /// <summary>
    /// The harness asks for gzip on every request, so the pipeline answers it, and the body kept
    /// here is the one it wrote: the content coding is on the header and in the bytes, and undoing
    /// it is the reader's, as it is for a client.
    /// </summary>
    [VerifyTest]
    [Grants("pets:read")]
    public async Task AfterAHarnessCallItReportsTheSame(
        ITestWebApp app,
        CancellationToken cancellationToken
    )
    {
        var response = await app.Get("/authorization/pets");

        Assert.Equal(200, LastResponse.Status);
        Assert.Equal(response.StatusCode, LastResponse.Status);
        Assert.StartsWith("application/json", LastResponse.ContentType);
        Assert.Equal("gzip", LastResponse.Headers["Content-Encoding"]);

        using var decoded = new GZipStream(
            new MemoryStream(LastResponse.Body),
            CompressionMode.Decompress
        );
        using var reader = new StreamReader(decoded, Encoding.UTF8);

        Assert.Contains("pets", await reader.ReadToEndAsync(cancellationToken));
    }

    [VerifyTest]
    public async Task ACreatedStatusTheClientSwallowsIsStillReported(
        ITestWebApp app,
        CancellationToken cancellationToken
    )
    {
        using var client = app.CreateHttpClient();
        using var response = await client.PostAsync(
            "/verbs/created",
            new StringContent(""),
            cancellationToken
        );

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(201, LastResponse.Status);
    }

    [VerifyTest]
    public async Task ItIsTheLastResponseNotTheFirst(ITestWebApp app)
    {
        await app.Get("/authorization/pets");
        await app.Get("/authorization/open");

        Assert.Equal(200, LastResponse.Status);
    }

    [VerifyTest]
    public void ReadingItBeforeAnyRequestFailsNamingTheTest()
    {
        var failure = Assert.Throws<InvalidOperationException>(() => LastResponse.Status);

        Assert.Contains(nameof(ReadingItBeforeAnyRequestFailsNamingTheTest), failure.Message);
        Assert.False(LastResponse.IsAvailable);
    }

    /// <summary>
    /// VerificationGlue runs a test from the start of its scope, so the test is already running
    /// while its container is built and its parameters are resolved. A response answered there is
    /// kept for that test, and the body reads it until it sends a request of its own.
    /// </summary>
    [VerifyTest]
    public async Task WhileTheTestIsPreparedItsResponsesAreKept(
        [WhilePreparing] Preparation seen,
        ITestWebApp app
    )
    {
        Assert.True(seen.TestWasRunning);
        Assert.Contains(nameof(WhileTheTestIsPreparedItsResponsesAreKept), seen.DisplayName);
        Assert.Contains(nameof(WhileTheTestIsPreparedItsResponsesAreKept), seen.Message);
        Assert.True(seen.AvailableAfterARequest);

        Assert.Equal(401, LastResponse.Status);

        await app.Get("/authorization/open");

        Assert.Equal(200, LastResponse.Status);
    }

    public sealed record Preparation(
        bool TestWasRunning,
        string DisplayName,
        string Message,
        bool AvailableAfterARequest
    );

    /// <summary>Runs inside the runner's preparation of the test, and reports what it saw.</summary>
    [AttributeUsage(AttributeTargets.Parameter)]
    internal sealed class WhilePreparingAttribute
        : Attribute,
            DependencyModules.Testing.Attributes.Interfaces.ITestParameterValueProvider
    {
        public void SetupServiceCollection(
            DependencyModules.Testing.Attributes.Interfaces.ITestMethodContext testMethod,
            Microsoft.Extensions.DependencyInjection.IServiceCollection serviceCollection,
            System.Reflection.ParameterInfo parameter
        ) { }

        public async Task<object?> GetParameterValueAsync(
            DependencyModules.Testing.Attributes.Interfaces.ITestMethodContext testMethod,
            IServiceProvider serviceProvider,
            System.Reflection.ParameterInfo parameter
        )
        {
            var context = VerificationGlue.Tests.TestContext.Current;
            var message = Assert
                .Throws<InvalidOperationException>(() => LastResponse.Status)
                .Message;

            var app = serviceProvider.GetRequiredService<ITestWebApp>();

            await app.Get("/authorization/pets");

            return new Preparation(
                context is { IsRunning: true },
                context?.DisplayName ?? "",
                message,
                LastResponse.IsAvailable
            );
        }
    }
}

/// <summary>Reads its own answer while <see cref="LastResponseTests"/> reads its.</summary>
public class LastResponseIsolationTests
{
    [VerifyTest]
    public async Task AParallelTestSeesOnlyItsOwnResponse(ITestWebApp app)
    {
        for (var round = 0; round < 20; round++)
        {
            var response = await app.Get("/authorization/open");

            Assert.Equal(200, response.StatusCode);
            Assert.Equal(200, LastResponse.Status);
            Assert.False(LastResponse.Headers.ContainsKey("WWW-Authenticate"));
        }
    }
}
