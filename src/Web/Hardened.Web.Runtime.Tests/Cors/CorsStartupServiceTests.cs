using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Middleware;
using Hardened.Shared.Runtime.Application;
using Hardened.Web.Runtime.Cors;
using Hardened.Web.Runtime.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Hardened.Web.Runtime.Tests.Cors;

/// <summary>
/// Whether the CORS filter is in the pipeline at all.
///
/// <para>
/// <c>CorsFilterTests</c> covers what the filter does once it runs. This covers the decision one
/// level up, which is opt-in by configuration: an application that allowed no origin must not have
/// the filter installed, because a filter that is present answers every <c>OPTIONS</c> request
/// with 204 and short-circuits the chain whether or not any origin was allowed.
/// </para>
///
/// <para>
/// The startup service itself is <c>internal</c>, so it is reached the way an application reaches
/// it — through <c>HardenedWebModule</c>'s registrations.
/// </para>
/// </summary>
public class CorsStartupServiceTests
{
    /// <summary>
    /// Builds the module's registrations, replaces the environment-derived CORS configuration with
    /// <paramref name="configuration"/>, and returns the provider along with the middleware
    /// service the startup services will install into.
    /// </summary>
    private static (IServiceProvider provider, IMiddlewareService middleware) Application(
        CorsConfiguration configuration
    )
    {
        var services = new ServiceCollection();

        new HardenedWebModule().ConfigureServices(services);

        var middleware = Substitute.For<IMiddlewareService>();

        // Registered after the module, so it wins the resolve: the module's own registration reads
        // the process environment, which a test must not depend on.
        services.AddSingleton(configuration);
        services.AddSingleton(middleware);

        return (services.BuildServiceProvider(), middleware);
    }

    private static async Task RunStartup(IServiceProvider provider)
    {
        foreach (var startupService in provider.GetServices<IStartupService>())
        {
            await startupService.Startup(provider);
        }
    }

    [VerifyTest]
    public void TheWebModuleRegistersAStartupServiceForCors()
    {
        var services = new ServiceCollection();

        new HardenedWebModule().ConfigureServices(services);

        Assert.Contains(services, descriptor => descriptor.ServiceType == typeof(IStartupService));
    }

    /// <summary>
    /// The filter is installed whether or not an origin is configured.
    ///
    /// <para>
    /// It used to be conditional, which combined badly with the configuration being loaded from an
    /// environment variable inside the DI factory: a misspelled <c>CORS_ALLOWED_ORIGINS</c> meant
    /// not "CORS allows nothing" but "CORS is not installed", and those look identical from outside
    /// until a browser disagrees. Installing always is safe now that a request with no
    /// <c>Origin</c> header is passed straight through and an <c>OPTIONS</c> is only intercepted
    /// when it carries <c>Access-Control-Request-Method</c>.
    /// </para>
    /// </summary>
    [VerifyTest]
    public async Task NoAllowedOriginStillInstallsTheMiddleware()
    {
        var (provider, middleware) = Application(new CorsConfiguration());

        await RunStartup(provider);

        middleware.Received(1).Use(Arg.Any<Func<IExecutionContext, IExecutionFilter>>());
    }

    [VerifyTest]
    public async Task AnAllowedOriginInstallsTheMiddleware()
    {
        var configuration = new CorsConfiguration();

        configuration.AllowOrigin("https://app.example.com");

        var (provider, middleware) = Application(configuration);

        await RunStartup(provider);

        middleware.Received(1).Use(Arg.Any<Func<IExecutionContext, IExecutionFilter>>());
    }

    /// <summary>
    /// What was installed is the CORS filter, resolved from the container rather than constructed
    /// on the spot — so it carries the same configuration the decision was made from.
    /// </summary>
    [VerifyTest]
    public async Task TheInstalledMiddlewareIsTheContainersCorsFilter()
    {
        var configuration = new CorsConfiguration();

        configuration.AllowOrigin("https://app.example.com");

        var (provider, middleware) = Application(configuration);

        Func<IExecutionContext, IExecutionFilter>? installed = null;

        middleware.Use(Arg.Do<Func<IExecutionContext, IExecutionFilter>>(func => installed = func));

        await RunStartup(provider);

        Assert.NotNull(installed);
        Assert.Same(
            provider.GetRequiredService<CorsFilter>(),
            installed!(Substitute.For<IExecutionContext>())
        );
    }

    /// <summary>
    /// The module's own CORS configuration is built from the process environment, which is the
    /// only way an operator can allow an origin without a code change.
    /// </summary>
    [VerifyTest]
    public void TheModulesCorsConfigurationIsLoadedFromTheEnvironment()
    {
        var previous = Environment.GetEnvironmentVariable(
            CorsConfiguration.DefaultEnvironmentVariable
        );

        Environment.SetEnvironmentVariable(
            CorsConfiguration.DefaultEnvironmentVariable,
            "https://from-environment.example.com"
        );

        try
        {
            var services = new ServiceCollection();

            new HardenedWebModule().ConfigureServices(services);

            var configuration = services
                .BuildServiceProvider()
                .GetRequiredService<CorsConfiguration>();

            Assert.True(configuration.IsOriginAllowed("https://from-environment.example.com"));
        }
        finally
        {
            Environment.SetEnvironmentVariable(
                CorsConfiguration.DefaultEnvironmentVariable,
                previous
            );
        }
    }

    /// <summary>
    /// An application's own configuration stands whichever side of the module it is registered on.
    /// A library module's ran first on the host and was replaced, while the tests, whose entry
    /// point is the library, ran it last and passed.
    /// </summary>
    [VerifyTest]
    [Row(true)]
    [Row(false)]
    public void AnApplicationsOwnConfigurationStandsInEitherOrder(bool registeredFirst)
    {
        var own = new CorsConfiguration();
        var services = new ServiceCollection();

        if (registeredFirst)
        {
            services.AddSingleton(own);
        }

        new HardenedWebModule().ConfigureServices(services);

        if (!registeredFirst)
        {
            services.AddSingleton(own);
        }

        Assert.Same(own, services.BuildServiceProvider().GetRequiredService<CorsConfiguration>());
    }

    /// <summary>
    /// The filter is a singleton, so the instance the middleware installs is the one every request
    /// runs through rather than a new one per resolve.
    /// </summary>
    [VerifyTest]
    public void TheCorsFilterIsASingleton()
    {
        var (provider, _) = Application(new CorsConfiguration());

        Assert.Same(
            provider.GetRequiredService<CorsFilter>(),
            provider.GetRequiredService<CorsFilter>()
        );
    }

    #region composed twice

    /// <summary>
    /// H-30. An application composing two web modules logged the "no allowed origins" notice
    /// twice, byte-identical.
    /// </summary>
    /// <remarks>
    /// The notice was the visible half. The same second registration also put a second CORS filter
    /// in the middleware chain, so every request ran the filter twice - which is the half worth
    /// fixing, and which a duplicated log line was the only sign of.
    /// </remarks>
    [VerifyTest]
    public void TheModuleAppliedTwiceRegistersOneStartupService()
    {
        var services = new ServiceCollection();

        new HardenedWebModule().ConfigureServices(services);
        new HardenedWebModule().ConfigureServices(services);

        // Named rather than typed: the startup service is internal, and these reach it the way an
        // application does - through the module's registrations.
        Assert.Single(
            services,
            descriptor =>
                descriptor.ServiceType == typeof(IStartupService)
                && descriptor.ImplementationType?.Name == "CorsStartupService"
        );
    }

    /// <summary>And so the filter goes into the chain once.</summary>
    [VerifyTest]
    public async Task TheModuleAppliedTwiceInstallsOneFilter()
    {
        var services = new ServiceCollection();

        new HardenedWebModule().ConfigureServices(services);
        new HardenedWebModule().ConfigureServices(services);

        var middleware = Substitute.For<IMiddlewareService>();

        services.AddSingleton(new CorsConfiguration());
        services.AddSingleton(middleware);

        var provider = services.BuildServiceProvider();

        await RunStartup(provider);

        middleware.Received(1).Use(Arg.Any<Func<IExecutionContext, IExecutionFilter>>());
    }

    #endregion
}
