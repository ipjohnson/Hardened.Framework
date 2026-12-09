using Hardened.Web.StaticContent;
using Microsoft.Extensions.DependencyInjection;

namespace Hardened.IntegrationTests.StaticContent.SUT.Tests;

/// <summary>
/// This application declares no <c>&lt;HardenedStaticContent&gt;</c> items, so it has no manifest
/// and serves from its directory.
/// </summary>
public class SourceSelectionTests
{
    [VerifyTest]
    public void AnApplicationWithoutAManifestServesFromItsDirectory(ITestWebApp app)
    {
        Assert.Null(app.RootServiceProvider.GetService<IStaticContentManifest>());

        var source = app.RootServiceProvider.GetRequiredService<IStaticContentSource>();

        Assert.IsType<FileSystemContentSource>(source);
        Assert.True(source.Enabled);
    }
}
