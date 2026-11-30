using Hardened.Web.StaticContent;
using Microsoft.Extensions.DependencyInjection;

namespace Hardened.IntegrationTests.StaticContent.Manifest.SUT.Tests;

/// <summary>
/// This application declares <c>&lt;HardenedStaticContent&gt;</c> items, so the build generates a
/// manifest and the application serves from it.
/// </summary>
public class SourceSelectionTests
{
    [ModuleTest]
    public void AnApplicationWithAManifestServesFromTheManifest(ITestWebApp app)
    {
        Assert.NotNull(app.RootServiceProvider.GetService<IStaticContentManifest>());

        var source = app.RootServiceProvider.GetRequiredService<IStaticContentSource>();

        Assert.IsType<ManifestContentSource>(source);
        Assert.True(source.Enabled);
    }
}
