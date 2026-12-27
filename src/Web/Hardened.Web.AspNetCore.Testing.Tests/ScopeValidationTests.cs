using System.Reflection;
using DependencyModules.Testing.Attributes.Interfaces;
using Hardened.Shared.Runtime.Application;
using Hardened.Web.AspNetCore.Runtime;
using Hardened.Web.Testing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hardened.Web.AspNetCore.Testing.Tests;

/// <summary>
/// Both containers this host builds validate scopes and every registration, as every test
/// container does, whatever environment the test names.
/// </summary>
public class ScopeValidationTests
{
    [VerifyTest]
    public void TheWebApplicationRefusesASingletonThatTakesAScopedService()
    {
        var services = Capturing();
        var attribute = new AspNetCoreTestingAttribute();
        var context = new MarkerContext();
        var created = attribute.CreateHost(context, services);

        services.AddSingleton<ITestHost>(_ => created);

        var exception = Assert.Throws<AggregateException>(() =>
            attribute.BuildServiceProvider(context, services)
        );

        Assert.Contains("Cannot consume scoped service", exception.Message);
        Assert.Contains(typeof(OrderCache).FullName!, exception.Message);
    }

    [VerifyTest]
    public void ThePlainContainerRefusesASingletonThatTakesAScopedService()
    {
        var services = Capturing();

        services.AddSingleton<ITestHost>(_ => new PipelineHost(
            new ServiceCollection().BuildServiceProvider()
        ));

        var exception = Assert.Throws<AggregateException>(() =>
            new AspNetCoreTestingAttribute().BuildServiceProvider(null!, services)
        );

        Assert.Contains("Cannot consume scoped service", exception.Message);
    }

    private static ServiceCollection Capturing()
    {
        var services = new ServiceCollection();

        services.AddLogging();
        services.AddHardenedEnvironment(new EnvironmentImpl("test"));

        new AspNetCoreRuntime().PopulateServiceCollection(services);

        services.AddScoped<ScopedOrder>();
        services.AddSingleton<OrderCache>();

        return services;
    }

    public sealed class ScopedOrder;

    public sealed class OrderCache(ScopedOrder order)
    {
        public ScopedOrder Order { get; } = order;
    }

    private sealed class MarkerContext : ITestMethodContext
    {
        public MethodInfo Method { get; } =
            typeof(MarkerContext).GetMethod(
                nameof(Marker),
                BindingFlags.NonPublic | BindingFlags.Static
            )!;

        public IReadOnlyList<Attribute> Attributes { get; } = [];

        private static void Marker() { }
    }
}
