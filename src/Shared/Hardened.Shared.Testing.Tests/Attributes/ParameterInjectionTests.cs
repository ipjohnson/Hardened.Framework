using DependencyModules.Testing.Impl;
using Hardened.Shared.Testing.Attributes;
using Hardened.Shared.Testing.Impl;
using Hardened.Shared.Testing.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using VerificationGlue.Mocks;
using static Hardened.Shared.Testing.Tests.Infrastructure.ExactTypeSyntax;
using DependencyModulesMock = DependencyModules.Testing.Attributes.MockAttribute;
using HardenedTestContext = Hardened.Shared.Testing.Impl.TestContext;

namespace Hardened.Shared.Testing.Tests.Attributes;

/// <summary>
/// What a test method's parameters are filled with when DependencyModules resolves them, and where
/// each value comes from.
/// </summary>
/// <remarks>
/// <para>
/// These drive the resolution pipeline by hand rather than by declaring test methods and inspecting
/// their own arguments. A test that receives its arguments from the machinery it is testing cannot
/// fail usefully: if injection silently supplied the wrong thing, the assertion inside it is
/// reading the wrong thing too; and the one case that matters most — a parameter nothing can
/// supply — aborts the test before any assertion runs, so it can only be observed from outside.
/// </para>
/// <para>
/// <see cref="BuildArguments{T}"/> reproduces the order DependencyModules' runners use, which is
/// the part that decides who wins: the application's modules register first, then parameter
/// providers, then the entry point.
/// </para>
/// <para>
/// The targets name DependencyModules' <c>MockAttribute</c> through an alias.
/// VerificationGlue.Tests adds a global alias that binds a bare <c>[Mock]</c> to its own attribute,
/// which <c>TestParameterResolver</c> does not read, so a bare <c>[Mock]</c> here would hand back
/// the real service. The mock comes from <see cref="VerificationGlueMockSupportAttribute"/> in
/// Bootstrap.cs.
/// </para>
/// </remarks>
public partial class ParameterInjectionTests
{
    private class InjectionTargets
    {
        public void AService(IGreetingService greetingService) { }

        public void TheTestContext(ITestContext context) { }

        public void AMockedService([DependencyModulesMock] IGreetingService greetingService) { }

        public void ServiceContextAndMockTogether(
            ITestContext context,
            GreetingConsumer consumer,
            [DependencyModulesMock] IGreetingService greetingService
        ) { }

        public void SomethingNothingCanSupply(INeverRegisteredService service) { }

        public void TheContainerItself(IServiceProvider provider) { }
    }

    private static (TestParameterResolver Resolver, ServiceProvider Provider) BuildContainer<T>(
        string methodName
    )
    {
        var context = FakeTestMethodContext.For<T>(methodName);
        var collection = new ServiceCollection();

        // 1. the application's own registrations, as the entry point's module supplies them
        new AssemblyEntryPointModule().ConfigureServices(collection);

        // 2. parameter providers — this is where [Mock] puts its mock, after the application
        var resolver = new TestParameterResolver(context);
        resolver.SetupServiceCollection(collection);

        // 3. the harness's own registrations
        new HardenedTestEntryPointAttribute(
            typeof(AssemblyEntryPointModule)
        ).SetupServiceCollection(context, collection);

        return (resolver, collection.BuildServiceProvider());
    }

    private static async Task<object?[]> BuildArguments<T>(string methodName)
    {
        var (resolver, provider) = BuildContainer<T>(methodName);

        return await resolver.ResolveArgumentsAsync(provider, []);
    }

    [VerifyTest]
    public async Task AServiceParameterComesFromTheApplicationsOwnRegistration()
    {
        var arguments = await BuildArguments<InjectionTargets>(nameof(InjectionTargets.AService));

        IsExactly<RealGreetingService>(Single(arguments));
    }

    [VerifyTest]
    public async Task TheTestContextIsInjectableLikeAnyOtherService()
    {
        var arguments = await BuildArguments<InjectionTargets>(
            nameof(InjectionTargets.TheTestContext)
        );

        var context = IsExactly<HardenedTestContext>(Single(arguments));

        Verify(context.Retry is not null);
    }

    [VerifyTest]
    public async Task AMockParameterIsAMockAndNotTheRealService()
    {
        var arguments = await BuildArguments<InjectionTargets>(
            nameof(InjectionTargets.AMockedService)
        );

        var greeting = Is<IGreetingService>(Single(arguments));

        Verify(greeting.GetType() != typeof(RealGreetingService));

        greeting.Greet("world").Returns("mocked");
        Verify(greeting.Greet("world") == "mocked");
    }

    /// <summary>
    /// The behaviour that makes <c>[Mock]</c> worth more than constructing a mock in the test body:
    /// it is registered after the application's own service, so everything the container builds
    /// afterwards is built against the mock. A <c>[Mock]</c> the test alone could see would leave
    /// the service under test talking to the real implementation.
    /// </summary>
    [VerifyTest]
    public async Task AMockReplacesTheApplicationsServiceForEverythingElseInTheContainer()
    {
        var arguments = await BuildArguments<InjectionTargets>(
            nameof(InjectionTargets.ServiceContextAndMockTogether)
        );

        var consumer = IsExactly<GreetingConsumer>(arguments[1]);
        var greeting = Is<IGreetingService>(arguments[2]);

        Verify(ReferenceEquals(greeting, consumer.GreetingService));
        Verify(consumer.GreetingService.GetType() != typeof(RealGreetingService));
    }

    [VerifyTest]
    public async Task AMockedDependencyDrivesTheServiceUnderTest()
    {
        var arguments = await BuildArguments<InjectionTargets>(
            nameof(InjectionTargets.ServiceContextAndMockTogether)
        );

        var consumer = IsExactly<GreetingConsumer>(arguments[1]);
        var greeting = Is<IGreetingService>(arguments[2]);

        greeting.Greet("world").Returns("mocked");

        Verify(consumer.GreetWorld() == "mocked");
        greeting.Received(1).Greet("world");
    }

    [VerifyTest]
    public async Task ContextServiceAndMockParametersAreEachSuppliedInOneCall()
    {
        var arguments = await BuildArguments<InjectionTargets>(
            nameof(InjectionTargets.ServiceContextAndMockTogether)
        );

        Verify(arguments.Length == 3);
        IsExactly<HardenedTestContext>(arguments[0]);
        IsExactly<GreetingConsumer>(arguments[1]);
        Is<IGreetingService>(arguments[2]);
    }

    /// <summary>
    /// An interface nothing registers cannot be constructed either, so resolution fails rather than
    /// handing the test a null it would dereference several lines later.
    /// </summary>
    /// <remarks>
    /// The type of the failure is asserted and its message is not. As of 2026-08-11 the message is
    /// "Instances of abstract classes cannot be created.", which names neither the parameter nor its
    /// type — reported as a diagnostic gap rather than pinned here, so that improving it does not
    /// break this test.
    /// </remarks>
    [VerifyTest]
    public async Task AParameterNothingCanSupplyFailsRatherThanArrivingAsNull()
    {
        await ThrowsExactlyAsync<InvalidOperationException>(() =>
            BuildArguments<InjectionTargets>(nameof(InjectionTargets.SomethingNothingCanSupply))
        );
    }

    [VerifyTest]
    public async Task TheContainerItselfCanBeAskedForByParameter()
    {
        var (resolver, provider) = BuildContainer<InjectionTargets>(
            nameof(InjectionTargets.TheContainerItself)
        );

        var arguments = await resolver.ResolveArgumentsAsync(provider, []);

        Verify(ReferenceEquals(provider, Single(arguments)));
    }

    /// <summary>
    /// Registration has to happen while the collection is still open. Resolving without it would
    /// skip every parameter attribute, and a <c>[Mock]</c> parameter would quietly hand back the
    /// real service — so the resolver refuses instead.
    /// </summary>
    [VerifyTest]
    public async Task ResolvingWithoutTheRegistrationPassIsRefused()
    {
        var resolver = new TestParameterResolver(
            FakeTestMethodContext.For<InjectionTargets>(nameof(InjectionTargets.AMockedService))
        );

        await ThrowsExactlyAsync<InvalidOperationException>(() =>
            resolver.ResolveArgumentsAsync(new ServiceCollection().BuildServiceProvider(), [])
        );
    }
}
