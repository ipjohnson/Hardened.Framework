using DependencyModules.Runtime.Interfaces;
using Hardened.Shared.Runtime.Application;
using Hardened.Shared.Runtime.Configuration;
using Hardened.Shared.Testing.Attributes;
using Hardened.Shared.Testing.Impl;
using Hardened.Shared.Testing.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using HardenedTestContext = Hardened.Shared.Testing.Impl.TestContext;

namespace Hardened.Shared.Testing.Tests.Attributes;

/// <summary>
/// <see cref="HardenedTestEntryPointAttribute"/> is what turns a test method into an application:
/// it builds the environment, runs every registration hook in scope, and hands the container back
/// for the test's parameters to be resolved from.
/// </summary>
/// <remarks>
/// <para>
/// Driven directly rather than through the runner's container. The attribute's whole job is to
/// decide what a test can see, so a test that could only observe it from inside the container it
/// built would be reporting on itself — a hook that silently never ran would leave the assertion
/// looking at exactly the same container as one that did.
/// </para>
/// <para>
/// The attribute registers a logger provider only when a running-test provider is installed.
/// VerificationGlue installs one before a test runs, and <c>CurrentTestTests</c>, which removes it,
/// runs after every test here has finished.
/// </para>
/// </remarks>
public partial class HardenedTestEntryPointSetupTests
{
    private static (IServiceProvider Provider, ServiceCollection Collection) Setup<T>(
        string methodName,
        Action<ServiceCollection>? beforeSetup = null
    )
    {
        var collection = new ServiceCollection();
        collection.AddSingleton(new StartupLog());
        beforeSetup?.Invoke(collection);

        new HardenedTestEntryPointAttribute(
            typeof(AssemblyEntryPointModule)
        ).SetupServiceCollection(FakeTestMethodContext.For<T>(methodName), collection);

        return (collection.BuildServiceProvider(), collection);
    }

    private class UsesTheAssemblyEnvironment
    {
        public void Method() { }
    }

    [EnvironmentName("class-environment")]
    [EnvironmentValue("class-scoped-value", "from-class")]
    private class DeclaresClassLevelEnvironment
    {
        public void Method() { }

        [EnvironmentName("method-environment")]
        [EnvironmentValue("method-scoped-value", "from-method")]
        public void MethodWithItsOwnEnvironment() { }
    }

    private class DeclaresTwoValuesOnOneMethod
    {
        [EnvironmentValue("first-value", "one")]
        [EnvironmentValue("second-value", "two")]
        public void Method() { }
    }

    // ---- environment name, across the three scopes -------------------------------------------

    /// <summary>
    /// The documented fallback, and the only one of the four rungs that cannot be reached from this
    /// assembly — Bootstrap.cs declares an assembly-level name, which is what the three tests below
    /// measure against. A method in an assembly that declares nothing gets "test".
    /// </summary>
    [VerifyTest]
    public void AnAssemblyThatNamesNoEnvironmentGetsTest()
    {
        var (provider, _) = Setup<ApplicationLogic>(nameof(ApplicationLogic.Start));

        Verify(provider.GetRequiredService<IHardenedEnvironment>().Name == "test");
    }

    [VerifyTest]
    public void TheAssemblyEnvironmentNameAppliesWhenNothingNarrowerNamesOne()
    {
        var (provider, _) = Setup<UsesTheAssemblyEnvironment>(
            nameof(UsesTheAssemblyEnvironment.Method)
        );

        Verify(provider.GetRequiredService<IHardenedEnvironment>().Name == "assembly-environment");
    }

    [VerifyTest]
    public void AClassEnvironmentNameBeatsTheAssemblys()
    {
        var (provider, _) = Setup<DeclaresClassLevelEnvironment>(
            nameof(DeclaresClassLevelEnvironment.Method)
        );

        Verify(provider.GetRequiredService<IHardenedEnvironment>().Name == "class-environment");
    }

    [VerifyTest]
    public void AMethodEnvironmentNameBeatsBothTheClassAndTheAssembly()
    {
        var (provider, _) = Setup<DeclaresClassLevelEnvironment>(
            nameof(DeclaresClassLevelEnvironment.MethodWithItsOwnEnvironment)
        );

        Verify(provider.GetRequiredService<IHardenedEnvironment>().Name == "method-environment");
    }

    // ---- environment values ------------------------------------------------------------------

    /// <summary>
    /// Values accumulate rather than override: a method keeps everything its class and its assembly
    /// declared, and adds its own.
    /// </summary>
    [VerifyTest]
    public void EnvironmentValuesFromEveryScopeAreMerged()
    {
        var (provider, _) = Setup<DeclaresClassLevelEnvironment>(
            nameof(DeclaresClassLevelEnvironment.MethodWithItsOwnEnvironment)
        );

        var environment = provider.GetRequiredService<IHardenedEnvironment>();

        Verify(environment.Value<string>("method-scoped-value") == "from-method");
        Verify(environment.Value<string>("class-scoped-value") == "from-class");
        Verify(environment.Value<string>("assembly-scoped-value") == "from-assembly");
    }

    [VerifyTest]
    public void OneMethodMayDeclareSeveralValues()
    {
        var (provider, _) = Setup<DeclaresTwoValuesOnOneMethod>(
            nameof(DeclaresTwoValuesOnOneMethod.Method)
        );

        var environment = provider.GetRequiredService<IHardenedEnvironment>();

        Verify(environment.Value<string>("first-value") == "one");
        Verify(environment.Value<string>("second-value") == "two");
    }

    [VerifyTest]
    public void AMethodDoesNotSeeValuesDeclaredOnAnUnrelatedClass()
    {
        var (provider, _) = Setup<UsesTheAssemblyEnvironment>(
            nameof(UsesTheAssemblyEnvironment.Method)
        );

        var environment = provider.GetRequiredService<IHardenedEnvironment>();

        Verify(environment.Value<string>("class-scoped-value") is null);
        Verify(environment.Value<string>("assembly-scoped-value") == "from-assembly");
    }

    [RecordingEnvironment("hook-written-value", "written-by-hook")]
    private class DeclaresAnEnvironmentHook
    {
        public void Method() { }
    }

    [VerifyTest]
    public void EnvironmentHooksCanAddValuesOfTheirOwn()
    {
        var (provider, _) = Setup<DeclaresAnEnvironmentHook>(
            nameof(DeclaresAnEnvironmentHook.Method)
        );

        Verify(
            provider.GetRequiredService<IHardenedEnvironment>().Value<string>("hook-written-value")
                == "written-by-hook"
        );
    }

    /// <summary>
    /// The name is resolved before the hooks run, so a hook can branch on it rather than having to
    /// read the attributes again itself.
    /// </summary>
    [VerifyTest]
    public void EnvironmentHooksAreToldTheResolvedEnvironmentName()
    {
        var (provider, _) = Setup<DeclaresAnEnvironmentHook>(
            nameof(DeclaresAnEnvironmentHook.Method)
        );

        Verify(
            provider
                .GetRequiredService<IHardenedEnvironment>()
                .Value<string>("environment-name-seen-by-configure") == "assembly-environment"
        );
    }

    // ---- ordered hooks -----------------------------------------------------------------------

    [RecordingRegistration("class-first", Order = 1)]
    [RecordingParameterProvider("class-provider", Order = 1)]
    private class DeclaresOrderedHooks
    {
        [RecordingRegistration("method-last", Order = 99)]
        [RecordingRegistration("method-middle", Order = 50)]
        [RecordingParameterProvider("method-provider", Order = 99)]
        public void Method() { }
    }

    /// <summary>
    /// Order outranks where the attribute was declared. A hook on the class runs before one on the
    /// method when it asks for a lower order, which is what lets a package guarantee it registers
    /// before the tests that consume it.
    /// </summary>
    [VerifyTest]
    public void RegistrationHooksRunInDeclaredOrderNotScopeOrder()
    {
        var (_, collection) = Setup<DeclaresOrderedHooks>(nameof(DeclaresOrderedHooks.Method));

        var names = collection
            .Select(descriptor => descriptor.ImplementationInstance)
            .OfType<RegistrationMark>()
            .Select(mark => mark.Name);

        Verify(names.SequenceEqual(["class-first", "method-middle", "method-last"]));
    }

    [VerifyTest]
    public void ParameterProviderHooksRunInDeclaredOrderNotScopeOrder()
    {
        var (_, collection) = Setup<DeclaresOrderedHooks>(nameof(DeclaresOrderedHooks.Method));

        var names = collection
            .Select(descriptor => descriptor.ImplementationInstance)
            .OfType<ParameterProviderMark>()
            .Select(mark => mark.Name);

        Verify(names.SequenceEqual(["class-provider", "method-provider"]));
    }

    /// <summary>
    /// Parameter providers get a registration pass with no parameter in hand, so they can put
    /// services in place once for the whole test rather than once per parameter that names them.
    /// </summary>
    [VerifyTest]
    public void ParameterProviderHooksRegisterWithNoParameterInHand()
    {
        var (_, collection) = Setup<DeclaresOrderedHooks>(nameof(DeclaresOrderedHooks.Method));

        var marks = collection
            .Select(descriptor => descriptor.ImplementationInstance)
            .OfType<ParameterProviderMark>();

        foreach (var mark in marks)
        {
            Verify(!mark.Name.Contains(':'));
        }
    }

    [RecordingConfiguration("class-config", Order = 1)]
    private class DeclaresConfigurationHooks
    {
        [RecordingConfiguration("method-config", Order = 5)]
        public void Method() { }
    }

    [VerifyTest]
    public void ConfigurationHooksAmendTheRegisteredConfigurationPackageInDeclaredOrder()
    {
        var (provider, _) = Setup<DeclaresConfigurationHooks>(
            nameof(DeclaresConfigurationHooks.Method)
        );

        var environment = provider.GetRequiredService<IHardenedEnvironment>();
        var package = provider.GetRequiredService<IConfigurationPackage>();

        var log = new ConfigurationLog();
        foreach (var amender in package.ConfigurationValueAmenders(environment))
        {
            amender.ApplyConfiguration(environment, log);
        }

        Verify(log.Names.SequenceEqual(["class-config", "method-config"]));
    }

    // ---- startup ------------------------------------------------------------------------------

    [RecordingStartup("class-startup", Order = 1)]
    private class DeclaresStartupHooks
    {
        [RecordingStartup("method-startup-last", Order = 99)]
        [RecordingStartup("method-startup-middle", Order = 50)]
        public void Method() { }
    }

    [VerifyTest]
    public async Task StartupHooksRunInDeclaredOrderNotScopeOrder()
    {
        var (provider, _) = Setup<DeclaresStartupHooks>(nameof(DeclaresStartupHooks.Method));

        await new HardenedTestEntryPointAttribute(typeof(AssemblyEntryPointModule)).StartupAsync(
            FakeTestMethodContext.For<DeclaresStartupHooks>(nameof(DeclaresStartupHooks.Method)),
            provider
        );

        Verify(
            provider
                .GetRequiredService<StartupLog>()
                .Names.SequenceEqual([
                    "class-startup",
                    "method-startup-middle",
                    "method-startup-last",
                ])
        );
    }

    private sealed class RecordingStartupService : IStartupService
    {
        public bool Ran { get; private set; }

        public Task<bool> Startup(IServiceProvider rootProvider)
        {
            Ran = true;
            return Task.FromResult(true);
        }
    }

    /// <summary>
    /// The application's own startup services run before the test's, so a test never sees a
    /// half-started application.
    /// </summary>
    [VerifyTest]
    public async Task ApplicationStartupServicesRunBeforeTheTestMethod()
    {
        var startupService = new RecordingStartupService();

        var (provider, _) = Setup<UsesTheAssemblyEnvironment>(
            nameof(UsesTheAssemblyEnvironment.Method),
            collection => collection.AddSingleton<IStartupService>(startupService)
        );

        await new HardenedTestEntryPointAttribute(typeof(AssemblyEntryPointModule)).StartupAsync(
            FakeTestMethodContext.For<UsesTheAssemblyEnvironment>(
                nameof(UsesTheAssemblyEnvironment.Method)
            ),
            provider
        );

        Verify(startupService.Ran);
    }

    // ---- what the container always carries ----------------------------------------------------

    /// <summary>
    /// A service handed the application root resolves the same singletons the test does, so the two
    /// are looking at one application rather than at two copies of its registrations.
    /// </summary>
    /// <remarks>
    /// Identity of the provider object itself is deliberately not asserted. The root is built from
    /// the <c>IServiceProvider</c> passed to its factory, which is the container's root scope rather
    /// than the <c>ServiceProvider</c> the caller holds — a different object reaching the same
    /// registrations.
    /// </remarks>
    [VerifyTest]
    public void TheApplicationRootResolvesFromTheSameContainerAsTheTest()
    {
        var (provider, _) = Setup<UsesTheAssemblyEnvironment>(
            nameof(UsesTheAssemblyEnvironment.Method)
        );

        var root = provider.GetRequiredService<IApplicationRoot>();

        Verify(
            ReferenceEquals(
                provider.GetRequiredService<ITestContext>(),
                root.Provider.GetRequiredService<ITestContext>()
            )
        );
    }

    /// <summary>
    /// Disposing the root does not tear the container down: the harness built it and the harness
    /// disposes it, so a test that disposes what it was given does not take the container with it.
    /// </summary>
    [VerifyTest]
    public async Task DisposingTheApplicationRootLeavesTheContainerUsable()
    {
        var (provider, _) = Setup<UsesTheAssemblyEnvironment>(
            nameof(UsesTheAssemblyEnvironment.Method)
        );

        var root = provider.GetRequiredService<IApplicationRoot>();

        await root.DisposeAsync();

        Verify(provider.GetRequiredService<ITestContext>() is not null);
    }

    [VerifyTest]
    public void ATestContextIsRegisteredWithARetryEngineAttached()
    {
        var (provider, _) = Setup<UsesTheAssemblyEnvironment>(
            nameof(UsesTheAssemblyEnvironment.Method)
        );

        var context = provider.GetRequiredService<ITestContext>();

        Verify(context.GetType() == typeof(HardenedTestContext));
        Verify(context.Retry.GetType() == typeof(RetryEngine));
    }

    /// <summary>
    /// The context takes its token from the registered <see cref="TestCancellationToken"/>, which is
    /// the single place a run's cancellation would come from.
    /// </summary>
    [VerifyTest]
    public void TheTestContextTakesItsCancellationTokenFromTheRegisteredOne()
    {
        var (provider, _) = Setup<UsesTheAssemblyEnvironment>(
            nameof(UsesTheAssemblyEnvironment.Method)
        );

        Verify(
            provider.GetRequiredService<ITestContext>().CancellationRequest
                == provider.GetRequiredService<TestCancellationToken>().Token
        );
    }

    [VerifyTest]
    public void TheTestContextIsSharedAcrossEveryResolutionInOneTest()
    {
        var (provider, _) = Setup<UsesTheAssemblyEnvironment>(
            nameof(UsesTheAssemblyEnvironment.Method)
        );

        Verify(
            ReferenceEquals(
                provider.GetRequiredService<ITestContext>(),
                provider.GetRequiredService<ITestContext>()
            )
        );
    }

    private sealed class UnwantedLoggerProvider : ILoggerProvider
    {
        public void Dispose() { }

        public ILogger CreateLogger(string categoryName) => throw new NotSupportedException();
    }

    /// <summary>
    /// Logging is redirected to the test's output, and any provider the application registered is
    /// removed rather than added to — otherwise a test run writes to the application's real sinks.
    /// </summary>
    [VerifyTest]
    public void TheApplicationsOwnLoggerProvidersAreReplacedNotJoined()
    {
        var (provider, _) = Setup<UsesTheAssemblyEnvironment>(
            nameof(UsesTheAssemblyEnvironment.Method),
            collection => collection.AddSingleton<ILoggerProvider, UnwantedLoggerProvider>()
        );

        Verify(
            Single(provider.GetServices<ILoggerProvider>()).GetType()
                != typeof(UnwantedLoggerProvider)
        );
    }

    [VerifyTest]
    public void TheEnvironmentIsResolvableByServicesUnderTest()
    {
        var (provider, _) = Setup<UsesTheAssemblyEnvironment>(
            nameof(UsesTheAssemblyEnvironment.Method)
        );

        Verify(
            provider.GetRequiredService<IHardenedEnvironment>().GetType() == typeof(TestEnvironment)
        );
    }

    /// <summary>
    /// The same environment answers under both service types, so the module system and application
    /// code agree about which environment a test is running in.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The harness used to register the environment under <see cref="IHardenedEnvironment"/> alone.
    /// <see cref="IModuleEnvironment"/> then fell back to its own default and reported
    /// <c>Production</c> however the test was annotated, which made <c>[IfEnvironment]</c> — a
    /// shipped, template-default feature — impossible to exercise from a test at all.
    /// </para>
    /// <para>
    /// Asserted as identity rather than as two equal names, because two objects agreeing today is
    /// what the previous version looked like from the outside right up until one of them was asked
    /// something the other would have answered differently.
    /// </para>
    /// </remarks>
    [VerifyTest]
    public void TheEnvironmentIsRegisteredUnderBothInterfaces()
    {
        var (provider, _) = Setup<DeclaresClassLevelEnvironment>(
            nameof(DeclaresClassLevelEnvironment.Method)
        );

        var hardened = provider.GetRequiredService<IHardenedEnvironment>();
        var module = provider.GetRequiredService<IModuleEnvironment>();

        Verify(ReferenceEquals(hardened, module));
        Verify(hardened.Name == "class-environment");
        Verify(module.EnvironmentName == "class-environment");
    }
}
