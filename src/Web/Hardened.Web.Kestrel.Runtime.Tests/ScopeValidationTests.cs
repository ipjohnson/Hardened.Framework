using System.Net;
using Hardened.Shared.Runtime.Application;
using Hardened.Web.Runtime.Handlers;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hardened.Web.Kestrel.Runtime.Tests;

/// <summary>
/// <see cref="HardenedKestrelApplication.Create"/> validates the container in development and
/// nowhere else.
/// </summary>
public class ScopeValidationTests
{
    [VerifyTest]
    public void DevelopmentRefusesASingletonThatTakesAScopedServiceAtStartup()
    {
        var services = Application("development");

        services.AddScoped<Scoped>();
        services.AddSingleton<Capturer>();

        var exception = Assert.Throws<AggregateException>(() =>
            HardenedKestrelApplication.Create(services, Loopback)
        );

        Assert.Contains("Cannot consume scoped service", exception.Message);
        Assert.Contains(typeof(Capturer).FullName!, exception.Message);
    }

    /// <summary>
    /// Every registration the runtime module makes is checked as the container is built, so this
    /// is what holds the framework's own registrations to the rule.
    /// </summary>
    [VerifyTest]
    public async Task DevelopmentBuildsTheRuntimeModuleItself(CancellationToken cancellationToken)
    {
        await using var app = HardenedKestrelApplication.Create(
            Application("development"),
            Loopback
        );

        await app.StartAsync(cancellationToken);

        Assert.NotNull(app.Services.GetService<IWebExecutionHandlerService>());

        await app.StopAsync(cancellationToken);
    }

    [VerifyTest]
    public async Task ProductionKeepsTheDefaultOptions()
    {
        var services = Application("production");

        services.AddScoped<Scoped>();
        services.AddSingleton<Capturer>();

        await using var app = HardenedKestrelApplication.Create(services, Loopback);

        Assert.NotNull(app.Services.GetRequiredService<Capturer>().Scoped);
    }

    private static IServiceCollection Application(string environment)
    {
        var services = new ServiceCollection();

        services.AddLogging();
        services.AddHardenedEnvironment(new EnvironmentImpl(environment));

        new KestrelRuntime().PopulateServiceCollection(services);

        return services;
    }

    private static void Loopback(
        Microsoft.AspNetCore.Server.Kestrel.Core.KestrelServerOptions kestrel
    ) => kestrel.Listen(IPAddress.Loopback, 0);

    public sealed class Scoped;

    public sealed class Capturer(Scoped scoped)
    {
        public Scoped Scoped { get; } = scoped;
    }
}
