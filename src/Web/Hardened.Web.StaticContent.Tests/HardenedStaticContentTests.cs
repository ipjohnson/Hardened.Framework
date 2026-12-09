using DependencyModules.Runtime;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Hardened.Web.StaticContent.Tests;

/// <summary>
/// The module is keyed on <see cref="HardenedStaticContent.Path"/>: two installs over one directory
/// collapse into one, and two over different directories both load. Its source registration is a
/// <c>TryAdd</c>, so an application's own <see cref="IStaticContentSource"/> is kept.
/// </summary>
public class HardenedStaticContentTests
{
    [VerifyTest]
    public void TwoInstallsOverOneDirectoryCollapseIntoOne()
    {
        Assert.Equal(new HardenedStaticContent(), new HardenedStaticContent());
        Assert.Equal(
            new HardenedStaticContent().GetHashCode(),
            new HardenedStaticContent().GetHashCode()
        );

        Assert.Equal(
            new HardenedStaticContent { Path = null },
            new HardenedStaticContent { Path = null }
        );
        Assert.Equal(
            new HardenedStaticContent { Path = null }.GetHashCode(),
            new HardenedStaticContent { Path = null }.GetHashCode()
        );
    }

    [VerifyTest]
    public void TwoInstallsOverDifferentDirectoriesBothLoad()
    {
        Assert.NotEqual(new HardenedStaticContent(), new HardenedStaticContent { Path = "assets" });
    }

    [VerifyTest]
    public void AnApplicationsOwnSourceWins()
    {
        var own = Substitute.For<IStaticContentSource>();
        var services = new ServiceCollection();

        services.AddSingleton(own);
        services.AddModules(new HardenedStaticContent());

        using var provider = services.BuildServiceProvider();

        Assert.Same(own, provider.GetRequiredService<IStaticContentSource>());
        Assert.Single(
            services,
            descriptor => descriptor.ServiceType == typeof(IStaticContentSource)
        );
    }
}
