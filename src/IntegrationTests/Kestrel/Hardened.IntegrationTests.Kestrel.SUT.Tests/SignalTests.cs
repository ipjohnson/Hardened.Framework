using System.Net;
using Xunit;

namespace Hardened.IntegrationTests.Kestrel.SUT.Tests;

/// <summary>
/// What a request in flight gets when the process is stopped with a signal.
/// </summary>
/// <remarks>
/// <para>
/// The application's <c>Program.cs</c> ends with the plain <c>app.RunAsync()</c>, as the template's
/// Kestrel host does. <c>docker stop</c>, Kubernetes, Cloud Run and Container Apps stop a container
/// with <c>SIGTERM</c>; a terminal sends <c>SIGINT</c>.
/// </para>
/// <para>
/// The application runs as a process of its own, from its build output, because a signal goes to
/// a whole process and one raised inside the test host would stop the test run.
/// </para>
/// </remarks>
public sealed class SignalTests
{
    private static CancellationToken Token =>
        VerificationGlue.Tests.TestContext.Current!.CancellationToken;

    [VerifyTest]
    public async Task SigtermLetsAnInFlightRequestFinish()
    {
        await AnInFlightRequestFinishesAfter("TERM");
    }

    [VerifyTest]
    public async Task SigintLetsAnInFlightRequestFinish()
    {
        await AnInFlightRequestFinishesAfter("INT");
    }

    /// <summary>
    /// A request whose handler takes three seconds, the signal once the handler has started, and
    /// then: the process exits on its own with 0, and the response is a 200.
    /// </summary>
    /// <remarks>
    /// The exit code is asserted first because it names the failure: a process the signal
    /// terminated exits with 128 plus the signal's number, 143 for <c>SIGTERM</c>, and the request
    /// then fails on whatever the client tried next.
    /// </remarks>
    private static async Task AnInFlightRequestFinishesAfter(string signal)
    {
        Skip.When(OperatingSystem.IsWindows(), "Windows has no POSIX signals to send.");

        await using var application = await ApplicationProcess.Start();

        using var client = new HttpClient
        {
            BaseAddress = application.Address,
            Timeout = TimeSpan.FromSeconds(30),
        };

        var inFlight = client.GetAsync("/slow", Token);

        await application.Printed("IN FLIGHT");

        await application.Signal(signal);

        Assert.Equal(0, await application.ExitCode());

        using var response = await inFlight;

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
