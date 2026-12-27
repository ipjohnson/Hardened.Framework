using Hardened.Shared.Runtime.Application;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hardened.Shared.Runtime.Tests.Application;

public class HardenedServiceProviderExtensionsTests
{
    [VerifyTest]
    public void DevelopmentRefusesASingletonThatTakesAScopedService()
    {
        var services = Capturing(new EnvironmentImpl("development"));

        var exception = Assert.Throws<AggregateException>(() =>
            services.BuildHardenedServiceProvider()
        );

        Assert.Contains("Cannot consume scoped service", exception.Message);
    }

    [VerifyTest]
    public void TheEnvironmentNameIsComparedWithoutCase()
    {
        var services = Capturing(new EnvironmentImpl("Development"));

        Assert.Throws<AggregateException>(() => services.BuildHardenedServiceProvider());
    }

    [VerifyTest]
    public void ProductionBuildsWithTheDefaultOptions()
    {
        using var provider = Capturing(new EnvironmentImpl("production"))
            .BuildHardenedServiceProvider();

        Assert.NotNull(provider.GetRequiredService<Capturer>().Scoped);
    }

    [VerifyTest]
    public void DevelopmentRefusesAScopedServiceFromTheRoot()
    {
        var services = new ServiceCollection()
            .AddHardenedEnvironment(new EnvironmentImpl("development"))
            .AddScoped<Scoped>();

        using var provider = services.BuildHardenedServiceProvider();

        var exception = Assert.Throws<InvalidOperationException>(() =>
            provider.GetRequiredService<Scoped>()
        );

        Assert.Contains("from root provider", exception.Message);
    }

    [VerifyTest]
    public void DevelopmentRefusesARegistrationThatCannotBeConstructed()
    {
        var services = new ServiceCollection()
            .AddHardenedEnvironment(new EnvironmentImpl("development"))
            .AddSingleton<Capturer>();

        var exception = Assert.Throws<AggregateException>(() =>
            services.BuildHardenedServiceProvider()
        );

        Assert.Contains(nameof(Scoped), exception.Message);
    }

    /// <summary>
    /// The last registration is the one the container answers, so it is the one that decides.
    /// </summary>
    [VerifyTest]
    public void TheLastEnvironmentRegisteredDecides()
    {
        var services = Capturing(new EnvironmentImpl("production"))
            .AddHardenedEnvironment(new EnvironmentImpl("development"));

        Assert.Throws<AggregateException>(() => services.BuildHardenedServiceProvider());
    }

    [VerifyTest]
    public void TheFactoryBuildsTheSameWay()
    {
        var factory = new HardenedServiceProviderFactory();
        var services = Capturing(new EnvironmentImpl("development"));

        Assert.Same(services, factory.CreateBuilder(services));

        var exception = Assert.Throws<AggregateException>(() =>
            factory.CreateServiceProvider(services)
        );

        Assert.Contains("Cannot consume scoped service", exception.Message);
    }

    private static IServiceCollection Capturing(IHardenedEnvironment environment) =>
        new ServiceCollection()
            .AddHardenedEnvironment(environment)
            .AddScoped<Scoped>()
            .AddSingleton<Capturer>();

    public sealed class Scoped;

    public sealed class Capturer(Scoped scoped)
    {
        public Scoped Scoped { get; } = scoped;
    }
}
