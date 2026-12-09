using DependencyModules.Testing.Attributes.Interfaces;
using Hardened.Web.Runtime.Health;
using Microsoft.Extensions.DependencyInjection;

namespace Hardened.IntegrationTests.Authorization.SUT.Tests;

/// <summary>
/// The health probes under default-deny: refused to a caller who presents nothing, which is what a
/// load balancer is, unless the application opens them.
/// </summary>
public class PublicProbeTests
{
    [VerifyTest]
    public async Task UnderDefaultDenyAProbeRefusesAnAnonymousCaller(ITestWebApp testWebApp)
    {
        Assert.Equal(401, (await testWebApp.Get("/health/live")).StatusCode);
    }

    [VerifyTest]
    [OpenProbes]
    public async Task AllowAnonymousOpensBothProbes(ITestWebApp testWebApp)
    {
        Assert.InRange((await testWebApp.Get("/health/live")).StatusCode, 200, 299);
        Assert.InRange((await testWebApp.Get("/health/ready")).StatusCode, 200, 299);
    }

    /// <summary>The registration an application writes to open its probes.</summary>
    [AttributeUsage(AttributeTargets.Method)]
    internal sealed class OpenProbesAttribute : Attribute, ITestServiceSetupAttribute
    {
        public void SetupServiceCollection(
            ITestMethodContext testMethod,
            IServiceCollection serviceCollection
        ) => serviceCollection.AddSingleton(new HealthCheckConfiguration { AllowAnonymous = true });
    }
}
