using DependencyModules.Runtime.Interfaces;
using Microsoft.Extensions.DependencyInjection;

namespace Hardened.Shared.Runtime.Application;

/// <summary>
/// Builds an application's container the way every Hardened host does.
/// </summary>
/// <remarks>
/// <para>
/// In the <c>development</c> environment the container is built with
/// <see cref="ServiceProviderOptions.ValidateScopes"/> and
/// <see cref="ServiceProviderOptions.ValidateOnBuild"/>. A singleton that takes a scoped service
/// then fails at startup with "Cannot consume scoped service", rather than holding one scope's
/// instance for the life of the process and failing under load in production. Every other
/// environment builds with the default options, which check nothing and cost nothing per
/// resolution.
/// </para>
/// <para>
/// The environment is the one the collection holds, as <c>AddHardenedEnvironment</c> registers it.
/// An environment registered as a factory cannot be read before the container exists, so the name
/// is then the process's own, as <see cref="EnvironmentImpl"/> names it.
/// </para>
/// </remarks>
public static class HardenedServiceProviderExtensions
{
    /// <summary>
    /// Builds <paramref name="services"/>, validating scopes and every registration when the
    /// environment is <c>development</c>.
    /// </summary>
    public static ServiceProvider BuildHardenedServiceProvider(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);

        return IsDevelopment(services)
            ? services.BuildServiceProvider(
                new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }
            )
            : services.BuildServiceProvider();
    }

    private static bool IsDevelopment(IServiceCollection services) =>
        string.Equals(EnvironmentName(services), "development", StringComparison.OrdinalIgnoreCase);

    private static string EnvironmentName(IServiceCollection services)
    {
        string? moduleEnvironment = null;

        for (var i = services.Count - 1; i >= 0; i--)
        {
            var descriptor = services[i];

            // ImplementationInstance throws on a keyed descriptor.
            if (descriptor.IsKeyedService)
            {
                continue;
            }

            if (descriptor.ServiceType == typeof(IHardenedEnvironment))
            {
                return descriptor.ImplementationInstance is IHardenedEnvironment environment
                    ? environment.Name
                    : ProcessEnvironmentName();
            }

            if (
                moduleEnvironment == null
                && descriptor.ServiceType == typeof(IModuleEnvironment)
                && descriptor.ImplementationInstance is IModuleEnvironment module
            )
            {
                moduleEnvironment = module.EnvironmentName;
            }
        }

        return moduleEnvironment ?? ProcessEnvironmentName();
    }

    private static string ProcessEnvironmentName() =>
        Environment.GetEnvironmentVariable("HARDENED_ENVIRONMENT")
        ?? EnvironmentImpl.DefaultName(Environment.GetEnvironmentVariable);
}
