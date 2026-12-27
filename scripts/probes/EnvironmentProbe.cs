using DependencyModules.Runtime.Attributes;
using Hardened.Shared.Runtime.Application;

namespace Sample;

/// <summary>
/// Copied into a hardened-function scaffold by scripts/verify-templates.sh. It is registered only
/// in the development environment, so the file it writes proves that a local run resolves an
/// [IfEnvironment("development")] service, and the file holds the name the application reads.
/// </summary>
/// <remarks>
/// A startup service, because every host runs those before it takes a request, and a function
/// has no route to ask. It writes only when HARDENED_ENVIRONMENT_PROBE names a file, so the
/// scaffold's own tests run with it present and are unaffected.
/// </remarks>
[SingletonService]
[IfEnvironment("development")]
public class EnvironmentProbe(IHardenedEnvironment environment) : IStartupService
{
    public Task<bool> Startup(IServiceProvider rootProvider)
    {
        var path = Environment.GetEnvironmentVariable("HARDENED_ENVIRONMENT_PROBE");

        if (!string.IsNullOrEmpty(path))
        {
            File.WriteAllText(path, environment.Name);
        }

        return Task.FromResult(true);
    }
}
