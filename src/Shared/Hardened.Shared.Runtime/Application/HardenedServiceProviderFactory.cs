using Microsoft.Extensions.DependencyInjection;

namespace Hardened.Shared.Runtime.Application;

/// <summary>
/// Builds a generic host's container with
/// <see cref="HardenedServiceProviderExtensions.BuildHardenedServiceProvider"/>, so it is validated
/// in the Hardened <c>development</c> environment.
/// </summary>
/// <remarks>
/// For a host whose container the host builds rather than the application:
/// <code>
/// var host = new HostBuilder()
///     .UseServiceProviderFactory(new HardenedServiceProviderFactory())
///     .ConfigureFunctionsWorkerDefaults(worker => worker.UseHardened&lt;Application&gt;())
///     .Build();
///
/// builder.Host.UseServiceProviderFactory(new HardenedServiceProviderFactory());
/// </code>
/// A <c>WebApplicationBuilder</c> already validates when the ASP.NET Core environment is
/// <c>Development</c>. This makes the Hardened environment decide instead, so the two hosts agree
/// when <c>HARDENED_ENVIRONMENT</c> names <c>development</c> and nothing else does.
/// </remarks>
public sealed class HardenedServiceProviderFactory : IServiceProviderFactory<IServiceCollection>
{
    public IServiceCollection CreateBuilder(IServiceCollection services) => services;

    public IServiceProvider CreateServiceProvider(IServiceCollection containerBuilder) =>
        containerBuilder.BuildHardenedServiceProvider();
}
