using System.Reflection;
using DependencyModules.Runtime.Interfaces;
using DependencyModules.Testing.Attributes.Interfaces;
using DependencyModules.Testing.Impl;
using Hardened.Shared.Runtime.Application;
using Hardened.Shared.Runtime.Configuration;
using Hardened.Shared.Runtime.DependencyInjection;
using Hardened.Shared.Testing.Impl;
using Hardened.Shared.Testing.Logging;
using Hardened.Shared.Testing.Utilties;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace Hardened.Shared.Testing.Attributes;

[AttributeUsage(AttributeTargets.Assembly | AttributeTargets.Class | AttributeTargets.Method)]
public class HardenedTestEntryPointAttribute
    : Attribute,
        IDependencyModuleProvider,
        IModuleEnvironmentProvider,
        ITestServiceSetupAttribute,
        ITestStartupAttribute,
        ISharedTestRegistration,
        IServiceProviderBuilderAttribute
{
    public HardenedTestEntryPointAttribute(Type entryPoint)
    {
        EntryPoint = entryPoint;
    }

    public Type EntryPoint { get; }

    /// <summary>
    /// What this attribute registered that belongs to the test rather than to a container.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A test that builds a container per invocation rebuilds everything in it, and these four are
    /// the ones for which that has no reading. A test has one cancellation, so a second
    /// <see cref="TestCancellationToken"/> is a token nothing the test holds can trip. The
    /// environment is already one object on purpose - <c>SeededEnvironment</c> exists so the
    /// instance a module condition reads and the one a service resolves are the same - and building
    /// it again per container would undo that. <c>AppConfig</c> is assembled from the test's own
    /// attributes and is identical every time, so sharing it is the cheaper way to be correct.
    /// <see cref="ITestContext"/> holds the token and the logger, and is the test.
    /// </para>
    /// <para>
    /// <b>What is deliberately not here.</b> <c>ILoggerProvider</c> is per container and harmless,
    /// because every container writes to the same test output through <see cref="CurrentTest"/>.
    /// <c>IApplicationRoot</c> has to be per container: <c>ServiceProviderApplicationRoot</c> wraps
    /// whichever provider built it, so a shared one would hand every container the first
    /// container's services and quietly undo the isolation around it.
    /// </para>
    /// </remarks>
    IReadOnlyList<Type> ISharedTestRegistration.SharedServices =>
        [
            typeof(TestCancellationToken),
            typeof(IHardenedEnvironment),
            typeof(IModuleEnvironment),
            typeof(IConfigurationPackage),
            typeof(ITestContext),
        ];

    /// <summary>
    /// The entry point, with <see cref="HardenedCoreModule"/> loaded beside it.
    /// </summary>
    /// <remarks>
    /// An application's entry point reaches <see cref="HardenedCoreModule"/> through its host's
    /// module, and a library's does not, because a library names no host. Without it nothing
    /// registers <see cref="IConfigurationManager"/>, so a library test that took the library's own
    /// <c>IOptions</c> of a configuration model failed to resolve it. Module equality is by type, so
    /// for an application the second instance collapses into the one its host already imported.
    /// </remarks>
    public IDependencyModule GetModule()
    {
        return new EntryPointModule((IDependencyModule)Activator.CreateInstance(EntryPoint)!);
    }

    /// <summary>
    /// The environment the runner registers before it applies any module.
    /// </summary>
    /// <remarks>
    /// This is what puts an <c>[IfEnvironment]</c>-gated registration within a test's reach.
    /// <see cref="SetupServiceCollection"/> registers the same environment, but the runner calls
    /// it after the modules have been applied - by design, so a test registration beats an
    /// application one - which is after every module condition has already been decided. The
    /// runner asks this first, so the conditions are decided against the environment the test
    /// declares rather than a process default.
    /// </remarks>
    public IModuleEnvironment? ProvideEnvironment(MethodInfo testMethod)
    {
        return BuildEnvironment(AttributeCollection.FromMethodInfo(testMethod), testMethod);
    }

    public void SetupServiceCollection(
        ITestMethodContext testMethod,
        IServiceCollection serviceCollection
    )
    {
        var methodInfo = testMethod.Method;
        var attributeCollection = AttributeCollection.FromMethodInfo(methodInfo);

        // The instance the runner seeded for the module pass, when it did - the same one, so the
        // environment a module condition read and the one a service resolves are one object.
        var environment =
            SeededEnvironment(serviceCollection)
            ?? BuildEnvironment(attributeCollection, methodInfo);

        serviceCollection.AddLogging();

        // AddHardenedEnvironment rather than AddSingleton, which registers only IHardenedEnvironment
        // and leaves IModuleEnvironment unanswered - so the module system read Production however the
        // test was annotated, and [IfEnvironment], a template-default feature, could not be exercised
        // from a test at all. TestApplication has always done it this way; this is the path that had
        // not caught up.
        serviceCollection.AddHardenedEnvironment(environment);
        serviceCollection.AddSingleton<IApplicationRoot>(sp => new ServiceProviderApplicationRoot(
            sp
        ));
        serviceCollection.AddSingleton<ITestContext>(sp =>
        {
            var loggerType = typeof(ILogger<>).MakeGenericType(methodInfo.DeclaringType!);
            var logger = (ILogger)sp.GetRequiredService(loggerType);
            return new TestContext(sp.GetRequiredService<TestCancellationToken>().Token, logger);
        });
        serviceCollection.AddSingleton(new TestCancellationToken(CancellationToken.None));

        foreach (
            var registrationAttribute in attributeCollection.GetAttributes<IHardenedTestDependencyRegistrationAttribute>()
        )
        {
            registrationAttribute.RegisterDependencies(
                attributeCollection,
                methodInfo,
                environment,
                serviceCollection
            );
        }

        foreach (
            var parameterProviderAttribute in attributeCollection.GetAttributes<IHardenedParameterProviderAttribute>()
        )
        {
            parameterProviderAttribute.RegisterDependencies(
                attributeCollection,
                methodInfo,
                null,
                environment,
                serviceCollection
            );
        }

        var appConfig = new AppConfig();
        foreach (
            var configAttribute in attributeCollection.GetAttributes<IHardenedTestConfigurationAttribute>()
        )
        {
            configAttribute.Configure(attributeCollection, methodInfo, environment, appConfig);
        }
        serviceCollection.AddSingleton<IConfigurationPackage>(appConfig);

        serviceCollection.RemoveAll<ILoggerProvider>();

        // Writes where the test package shows a test's output, through CurrentTest. A container
        // built with no test package loaded - this attribute driven directly from a test of its
        // own - keeps no provider, rather than a console one nobody reads.
        if (CurrentTest.Provider != null)
        {
            serviceCollection.AddSingleton<ILoggerProvider>(
                _ => new JsonTestOutputLoggerProvider()
            );
        }
    }

    /// <summary>
    /// Builds the test's container with <see cref="ServiceProviderOptions.ValidateScopes"/> and
    /// <see cref="ServiceProviderOptions.ValidateOnBuild"/>, whatever environment the test names.
    /// </summary>
    /// <remarks>
    /// <para>
    /// A singleton that takes a scoped service then fails the test at container build with
    /// "Cannot consume scoped service", rather than passing here and failing under load in
    /// production. A scoped service resolved from the root container fails the same way, so a test
    /// that needs one creates a scope.
    /// </para>
    /// <para>
    /// The runner takes one builder, the narrowest, and picks between two on one level by metadata
    /// order. A host that owns the container, such as <c>[assembly: AspNetCoreTesting]</c>, sits on
    /// the assembly beside this attribute. So this attribute hands the build to any other builder
    /// the test carries, the narrowest first, and builds the container itself only when there is
    /// none. That builder validates the same way.
    /// </para>
    /// </remarks>
    public IServiceProvider BuildServiceProvider(
        ITestMethodContext testMethod,
        IServiceCollection serviceCollection
    )
    {
        var other = AttributeCollection
            .FromMethodInfo(testMethod.Method)
            .GetAttributes<IServiceProviderBuilderAttribute>()
            .FirstOrDefault(attribute => attribute is not HardenedTestEntryPointAttribute);

        if (other != null)
        {
            return other.BuildServiceProvider(testMethod, serviceCollection);
        }

        return serviceCollection.BuildServiceProvider(
            new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }
        );
    }

    public async Task StartupAsync(ITestMethodContext testMethod, IServiceProvider serviceProvider)
    {
        ApplicationLogic.StartWithWait(serviceProvider, null, 15);

        var methodInfo = testMethod.Method;
        var attributeCollection = AttributeCollection.FromMethodInfo(methodInfo);

        foreach (
            var startupAttribute in attributeCollection
                .GetAttributes<IHardenedTestStartupAttribute>()
                .OrderBy(a => a.Order)
        )
        {
            await startupAttribute.Startup(
                attributeCollection,
                methodInfo,
                serviceProvider.GetRequiredService<IHardenedEnvironment>(),
                serviceProvider
            );
        }
    }

    /// <summary>
    /// The environment <see cref="ProvideEnvironment"/> already handed the runner, or null on a
    /// path that never called it - the setup pipeline driven directly, or an older runner.
    /// </summary>
    private static IHardenedEnvironment? SeededEnvironment(IServiceCollection serviceCollection)
    {
        foreach (var descriptor in serviceCollection)
        {
            if (
                descriptor.ServiceType == typeof(IModuleEnvironment)
                && descriptor.ImplementationInstance is IHardenedEnvironment seeded
            )
            {
                return seeded;
            }
        }

        return null;
    }

    private static IHardenedEnvironment BuildEnvironment(
        AttributeCollection attributeCollection,
        MethodInfo methodInfo
    )
    {
        var environmentName =
            attributeCollection.GetAttribute<EnvironmentNameAttribute>()?.Name ?? "test";
        var environmentValueAttributes =
            attributeCollection.GetAttributes<EnvironmentValueAttribute>();
        var configAttributes =
            attributeCollection.GetAttributes<IHardenedTestEnvironmentAttribute>();

        var environmentDictionary = new Dictionary<string, object>();

        foreach (var attr in environmentValueAttributes)
        {
            environmentDictionary[attr.Variable] = attr.Value;
        }

        foreach (var configAttribute in configAttributes)
        {
            configAttribute.ConfigureEnvironment(
                attributeCollection,
                methodInfo,
                environmentName,
                environmentDictionary
            );
        }

        return new TestEnvironment(environmentName, environmentDictionary);
    }

    /// <summary>
    /// Loads the entry point and then <see cref="HardenedCoreModule"/>. The entry point comes first
    /// so that an application's own graph is walked before the core module is asked for, and its
    /// modules apply in the order they had without this wrapper.
    /// </summary>
    private sealed class EntryPointModule(IDependencyModule entryPoint) : IDependencyModule
    {
        public void PopulateServiceCollection(IServiceCollection serviceCollection) { }

        public IEnumerable<IDependencyModule> GetModules() =>
            [entryPoint, new HardenedCoreModule()];
    }
}
