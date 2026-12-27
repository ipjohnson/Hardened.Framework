using DependencyModules.Runtime.Interfaces;
using DependencyModules.Testing.Attributes.Interfaces;
using DependencyModules.Testing.Impl;
using Hardened.Shared.Runtime.Application;
using Hardened.Shared.Testing.Attributes;
using Hardened.Shared.Testing.Impl;
using Hardened.Shared.Testing.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace Hardened.Shared.Testing.Tests.Attributes;

/// <summary>
/// A test's container validates scopes and every registration as it is built, whatever
/// environment the test names.
/// </summary>
public class ScopeValidationTests
{
    /// <summary>
    /// Through the runner's own composition, so the builder it picks is the one under test.
    /// </summary>
    [VerifyTest]
    public async Task ASingletonThatTakesAScopedServiceFailsAtContainerBuild()
    {
        var context = FakeTestMethodContext.For<Targets>(nameof(Targets.Capturing));

        var exception = await ThrowsAsync<AggregateException>(async () =>
            await ModuleTestComposition.BuildAsync(
                new ServiceCollection(),
                [new HardenedTestEntryPointAttribute(typeof(CapturingModule)).GetModule()],
                context,
                [],
                null,
                null
            )
        );

        exception.Message.Should().Contain("Cannot consume scoped service");
        exception.Message.Should().Contain(typeof(OrderCache).FullName!);
    }

    [VerifyTest]
    public async Task AContainerWithoutOneBuilds()
    {
        var context = FakeTestMethodContext.For<Targets>(nameof(Targets.Assembly));

        await using var container = await ModuleTestComposition.BuildAsync(
            new ServiceCollection(),
            [new HardenedTestEntryPointAttribute(typeof(AssemblyEntryPointModule)).GetModule()],
            context,
            [],
            null,
            null
        );

        container
            .Services.GetRequiredService<IGreetingService>()
            .Should()
            .BeOfType<RealGreetingService>();
    }

    /// <summary>
    /// The development environment is not what turns it on in a test.
    /// </summary>
    [VerifyTest]
    public void TheEnvironmentTheTestNamesDoesNotTurnItOff()
    {
        var context = FakeTestMethodContext.For<Targets>(nameof(Targets.Production));

        var exception = Throws<AggregateException>(() =>
            new HardenedTestEntryPointAttribute(typeof(CapturingModule)).BuildServiceProvider(
                context,
                Capturing()
            )
        );

        exception.Message.Should().Contain("Cannot consume scoped service");
    }

    /// <summary>
    /// Another builder in scope owns the container, as <c>[assembly: AspNetCoreTesting]</c> does,
    /// so this attribute hands the build to it rather than racing it on metadata order.
    /// </summary>
    [VerifyTest]
    public void AnotherBuilderTheTestCarriesBuildsTheContainer()
    {
        var context = FakeTestMethodContext.For<Targets>(nameof(Targets.OwnBuilder));
        var services = Capturing();

        var provider = new HardenedTestEntryPointAttribute(
            typeof(CapturingModule)
        ).BuildServiceProvider(context, services);

        provider.Should().BeSameAs(RecordingBuilderAttribute.Built!);
        provider.GetRequiredService<OrderCache>().Order.Should().NotBeNull();
    }

    [VerifyTest]
    public void TestApplicationRefusesASingletonThatTakesAScopedService()
    {
        var exception = Throws<AggregateException>(() =>
            new TestApplication(
                new CapturingModule(),
                "",
                new TestEnvironment("test", new Dictionary<string, object>()),
                null
            )
        );

        exception.Message.Should().Contain("Cannot consume scoped service");
    }

    private static ServiceCollection Capturing()
    {
        var services = new ServiceCollection();

        new CapturingModule().ConfigureServices(services);

        return services;
    }

    private class Targets
    {
        [HardenedTestEntryPoint(typeof(CapturingModule))]
        public void Capturing() { }

        public void Assembly() { }

        [EnvironmentName("production")]
        public void Production() { }

        [RecordingBuilder]
        public void OwnBuilder() { }
    }

    [AttributeUsage(AttributeTargets.Method)]
    private sealed class RecordingBuilderAttribute : Attribute, IServiceProviderBuilderAttribute
    {
        public static IServiceProvider? Built { get; private set; }

        public IServiceProvider BuildServiceProvider(
            ITestMethodContext testMethod,
            IServiceCollection serviceCollection
        )
        {
            Built = serviceCollection.BuildServiceProvider();

            return Built;
        }
    }

    public sealed class ScopedOrder;

    public sealed class OrderCache(ScopedOrder order)
    {
        public ScopedOrder Order { get; } = order;
    }

    /// <summary>
    /// The registrations <c>[ScopedService]</c> and <c>[SingletonService]</c> generate on these two
    /// classes, written out so this module is the only one in the assembly that has them.
    /// </summary>
    public sealed class CapturingModule : IDependencyModule, IServiceCollectionConfiguration
    {
        public void PopulateServiceCollection(IServiceCollection serviceCollection)
        {
            ConfigureServices(serviceCollection);
        }

        public void ConfigureServices(IServiceCollection services)
        {
            services.AddScoped<ScopedOrder>();
            services.AddSingleton<OrderCache>();
        }
    }
}
