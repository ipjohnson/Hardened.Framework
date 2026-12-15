using System.Net;
using System.Text.Json;
using Xunit;

namespace Hardened.IntegrationTests.Kestrel.SUT.Tests;

/// <summary>
/// The environment a Kestrel host runs as when it is started the way a container platform starts
/// it: from its build output, with whatever variables the deployment set.
/// </summary>
/// <remarks>
/// The application gates its reference page on <c>development</c>, as the template does, so the
/// status of <c>/docs</c> shows what the module system decided as well as what the application's
/// code reads. Every test names all three variables, because a variable the runner's own process
/// carries would otherwise decide the answer.
/// </remarks>
public sealed class EnvironmentTests
{
    private static CancellationToken Token =>
        VerificationGlue.Tests.TestContext.Current!.CancellationToken;

    /// <summary>
    /// A deployment that names no environment runs as production and does not serve the
    /// development-only reference page.
    /// </summary>
    [VerifyTest]
    public async Task AHostStartedWithNoEnvironmentVariableRunsAsProduction()
    {
        await using var application = await ApplicationProcess.Start(
            ("HARDENED_ENVIRONMENT", null),
            ("DOTNET_ENVIRONMENT", null),
            ("ASPNETCORE_ENVIRONMENT", null)
        );

        Assert.Equal("production", await Name(application));
        Assert.Equal(HttpStatusCode.NotFound, await DocsStatus(application));
    }

    /// <summary>
    /// A deployment configured the .NET way names its environment through either .NET variable,
    /// in .NET's capitalisation, when <c>HARDENED_ENVIRONMENT</c> is unset.
    /// </summary>
    [VerifyTest]
    [Row("DOTNET_ENVIRONMENT", "Production", "production", HttpStatusCode.NotFound)]
    [Row("DOTNET_ENVIRONMENT", "Development", "development", HttpStatusCode.OK)]
    [Row("ASPNETCORE_ENVIRONMENT", "Production", "production", HttpStatusCode.NotFound)]
    [Row("ASPNETCORE_ENVIRONMENT", "Development", "development", HttpStatusCode.OK)]
    public async Task ADotNetVariableNamesTheEnvironment(
        string variable,
        string value,
        string expected,
        HttpStatusCode docs
    )
    {
        await using var application = await ApplicationProcess.Start(
            ("HARDENED_ENVIRONMENT", null),
            ("DOTNET_ENVIRONMENT", null),
            ("ASPNETCORE_ENVIRONMENT", null),
            (variable, value)
        );

        Assert.Equal(expected, await Name(application));
        Assert.Equal(docs, await DocsStatus(application));
    }

    /// <summary>
    /// <c>HARDENED_ENVIRONMENT</c> wins over a .NET variable that names another environment.
    /// </summary>
    [VerifyTest]
    public async Task HardenedEnvironmentWinsOverTheDotNetVariables()
    {
        await using var application = await ApplicationProcess.Start(
            ("HARDENED_ENVIRONMENT", "development"),
            ("DOTNET_ENVIRONMENT", "Production"),
            ("ASPNETCORE_ENVIRONMENT", "Production")
        );

        Assert.Equal("development", await Name(application));
        Assert.Equal(HttpStatusCode.OK, await DocsStatus(application));
    }

    private static async Task<string?> Name(ApplicationProcess application)
    {
        using var client = new HttpClient { BaseAddress = application.Address };

        var body = await client.GetStringAsync("/environment", Token);

        return JsonSerializer.Deserialize<string>(body);
    }

    private static async Task<HttpStatusCode> DocsStatus(ApplicationProcess application)
    {
        using var client = new HttpClient { BaseAddress = application.Address };

        using var response = await client.GetAsync("/docs", Token);

        return response.StatusCode;
    }
}
