using Hardened.Web.Runtime.Handlers;
using Hardened.Web.Runtime.OpenApi;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hardened.Web.Runtime.Tests.OpenApi;

/// <summary>
/// Two things the module has to get right, both of which look like boilerplate and are not: its
/// properties must survive the generated attribute, and its equality decides how many pages an
/// application can install.
/// </summary>
public class HardenedOpenApiUiTests
{
    private static IReadOnlyList<ServiceDescriptor> Register(params HardenedOpenApiUi[] modules)
    {
        var services = new ServiceCollection();

        foreach (var module in modules)
        {
            module.ConfigureServices(services);
        }

        return services.ToList();
    }

    private static IOpenApiUiConfiguration Configure(HardenedOpenApiUi module)
    {
        var services = new ServiceCollection();

        module.ConfigureServices(services);

        var provider = services
            .BuildServiceProvider()
            .GetServices<IWebExecutionRequestHandlerProvider>()
            .OfType<OpenApiUiProvider>()
            .Single();

        return provider.Configuration;
    }

    #region defaults

    /// <remarks>
    /// DependencyModules generates the module attribute with every property defaulting to
    /// <c>default(T)</c> and copies each onto the module, guarded by a null check only for the ones
    /// declared nullable. A non-nullable <c>string</c> here would be assigned null by
    /// <c>[HardenedOpenApiUi]</c> written with no arguments - so the annotations are load-bearing,
    /// and this is what says so.
    /// </remarks>
    [VerifyTest]
    public void ConfigureServices_UsesTheDefaultsWhenNothingIsSet()
    {
        var configuration = Configure(new HardenedOpenApiUi());

        Assert.Equal(HardenedOpenApiUi.DefaultPath, configuration.Path);
        Assert.Equal(HardenedOpenApiUi.DefaultTitle, configuration.Title);
        Assert.Equal(HardenedOpenApiUi.DefaultDocumentPath, configuration.DocumentPath);
        Assert.Equal(HardenedOpenApiUi.DefaultScriptUrl, configuration.ScriptUrl);
        Assert.Equal(HardenedOpenApiUi.DefaultScriptIntegrity, configuration.ScriptIntegrity);
    }

    [VerifyTest]
    public void ConfigureServices_CarriesWhatWasSet()
    {
        var configuration = Configure(
            new HardenedOpenApiUi
            {
                Path = "/docs/internal",
                Title = "Internal",
                DocumentPath = "/internal.json",
                ScriptUrl = "/assets/ui.js",
                ScriptIntegrity = "",
            }
        );

        Assert.Equal("/docs/internal", configuration.Path);
        Assert.Equal("Internal", configuration.Title);
        Assert.Equal("/internal.json", configuration.DocumentPath);
        Assert.Equal("/assets/ui.js", configuration.ScriptUrl);
        Assert.Equal("", configuration.ScriptIntegrity);
    }

    [VerifyTest]
    public void ConfigureServices_FallsBackWhenAPropertyIsNulled()
    {
        var configuration = Configure(
            new HardenedOpenApiUi
            {
                Path = null,
                Title = null,
                DocumentPath = null,
                ScriptUrl = null,
            }
        );

        Assert.Equal(HardenedOpenApiUi.DefaultPath, configuration.Path);
        Assert.Equal(HardenedOpenApiUi.DefaultTitle, configuration.Title);
        Assert.Equal(HardenedOpenApiUi.DefaultDocumentPath, configuration.DocumentPath);
        Assert.Equal(HardenedOpenApiUi.DefaultScriptUrl, configuration.ScriptUrl);
    }

    /// <summary>
    /// A request path always begins with a slash, so a page configured without one would match
    /// nothing and say nothing about why.
    /// </summary>
    [VerifyTest]
    public void ConfigureServices_GivesAPathWithoutALeadingSlashOne()
    {
        Assert.Equal(
            "/docs/internal",
            Configure(new HardenedOpenApiUi { Path = "docs/internal" }).Path
        );
    }

    #endregion

    #region equality, which is what decides how many pages install

    /// <summary>
    /// DependencyModules loads a module once per distinct value of its equality, so this is the whole
    /// mechanism behind installing a page per published specification.
    /// </summary>
    [VerifyTest]
    public void Equals_TellsTwoPathsApart()
    {
        Assert.NotEqual(
            new HardenedOpenApiUi { Path = "/docs" },
            new HardenedOpenApiUi { Path = "/docs/internal" }
        );
    }

    /// <summary>
    /// And treats one path as one page, however differently the two are configured. A second page at
    /// a path already taken could not be reached in any case - providers are consulted in reverse
    /// registration order, so it would only shadow the first.
    /// </summary>
    [VerifyTest]
    public void Equals_TreatsOnePathAsOnePageWhateverElseDiffers()
    {
        Assert.Equal(
            new HardenedOpenApiUi
            {
                Path = "/docs",
                Title = "One",
                DocumentPath = "/a.json",
            },
            new HardenedOpenApiUi
            {
                Path = "/docs",
                Title = "Two",
                DocumentPath = "/b.json",
            }
        );
    }

    [VerifyTest]
    public void Equals_HoldsForTheDefaultPathHoweverItIsSpelled()
    {
        Assert.Equal(new HardenedOpenApiUi(), new HardenedOpenApiUi { Path = "docs" });
        Assert.Equal(new HardenedOpenApiUi(), new HardenedOpenApiUi { Path = null });
    }

    [VerifyTest]
    public void GetHashCode_AgreesWithEquals()
    {
        Assert.Equal(
            new HardenedOpenApiUi { Path = "/docs", Title = "One" }.GetHashCode(),
            new HardenedOpenApiUi { Path = "docs", Title = "Two" }.GetHashCode()
        );

        Assert.NotEqual(
            new HardenedOpenApiUi { Path = "/docs" }.GetHashCode(),
            new HardenedOpenApiUi { Path = "/other" }.GetHashCode()
        );

        Assert.Equal(
            new HardenedOpenApiUi().GetHashCode(),
            new HardenedOpenApiUi { Path = null }.GetHashCode()
        );
    }

    #endregion

    /// <summary>
    /// Each page holds its own configuration rather than resolving one. Several may be installed, so
    /// a single registered <c>IOpenApiUiConfiguration</c> would be whichever module ran last and
    /// every page would render it.
    /// </summary>
    [VerifyTest]
    public void ConfigureServices_RegistersNoSharedConfiguration()
    {
        var registered = Register(
            new HardenedOpenApiUi(),
            new HardenedOpenApiUi { Path = "/docs/internal", Title = "Internal" }
        );

        Assert.DoesNotContain(
            registered,
            service => service.ServiceType == typeof(IOpenApiUiConfiguration)
        );

        Assert.Equal(
            2,
            registered.Count(service =>
                service.ServiceType == typeof(IWebExecutionRequestHandlerProvider)
            )
        );
    }

    /// <summary>
    /// The controller is shared, and registered once however many pages install.
    /// </summary>
    [VerifyTest]
    public void ConfigureServices_RegistersTheControllerOnce()
    {
        var registered = Register(
            new HardenedOpenApiUi(),
            new HardenedOpenApiUi { Path = "/docs/internal" }
        );

        Assert.Single(registered, service => service.ServiceType == typeof(OpenApiUiController));
    }

    /// <summary>
    /// The pinned URL and the hash have to move together: a hash is of exact bytes, so a URL bumped
    /// without its hash produces a page whose script never runs.
    /// </summary>
    [VerifyTest]
    public void DefaultScriptUrl_IsVersionPinnedSoItsIntegrityHashCanBe()
    {
        Assert.Contains("@scalar/api-reference@", HardenedOpenApiUi.DefaultScriptUrl);
        Assert.DoesNotContain("@latest", HardenedOpenApiUi.DefaultScriptUrl);
        Assert.StartsWith("sha384-", HardenedOpenApiUi.DefaultScriptIntegrity);
    }

    #region environments

    /// <summary>
    /// A page confined to some environments contributes nothing outside them.
    /// </summary>
    /// <remarks>
    /// Asserted as "no provider registered" rather than "the route answers 404", because the point
    /// is that the page is not built at all - no handler, no configuration, and nothing carrying
    /// the CDN script URL into a deployed application.
    /// </remarks>
    [VerifyTest]
    [Row("development", "development", true)]
    [Row("development,test", "test", true)]
    [Row("development, test", "TEST", true)]
    [Row("development", "production", false)]
    [Row("development,test", "staging", false)]
    public void EnvironmentsDecidesWhetherThePageIsInstalled(
        string environments,
        string running,
        bool expected
    )
    {
        var services = new ServiceCollection();

        new HardenedOpenApiUi { Environments = environments }.ConfigureServices(
            services,
            new StubEnvironment(running)
        );

        var installed = services
            .BuildServiceProvider()
            .GetServices<IWebExecutionRequestHandlerProvider>()
            .OfType<OpenApiUiProvider>()
            .Any();

        Assert.Equal(expected, installed);
    }

    /// <summary>
    /// The default is every environment, which is what every application installing this module
    /// before Environments existed already had.
    /// </summary>
    [VerifyTest]
    [Row(null)]
    [Row("")]
    [Row("   ")]
    public void WithoutEnvironmentsThePageIsInstalledEverywhere(string? environments)
    {
        var services = new ServiceCollection();

        new HardenedOpenApiUi { Environments = environments }.ConfigureServices(
            services,
            new StubEnvironment("production")
        );

        Assert.Contains(
            services.BuildServiceProvider().GetServices<IWebExecutionRequestHandlerProvider>(),
            provider => provider is OpenApiUiProvider
        );
    }

    /// <summary>
    /// In development the panel sends to the origin that served the page, because the document's
    /// <c>servers</c> name a fixed port and <c>PORT</c> moves the host off it. Elsewhere the panel
    /// follows the document.
    /// </summary>
    [VerifyTest]
    [Row("development", HardenedOpenApiUi.ServedOrigin)]
    [Row("Development", HardenedOpenApiUi.ServedOrigin)]
    [Row("test", null)]
    [Row("production", null)]
    public void InDevelopmentThePanelSendsToTheServedOrigin(string running, string? expected)
    {
        var services = new ServiceCollection();

        new HardenedOpenApiUi().ConfigureServices(services, new StubEnvironment(running));

        var configuration = services
            .BuildServiceProvider()
            .GetServices<IWebExecutionRequestHandlerProvider>()
            .OfType<OpenApiUiProvider>()
            .Single()
            .Configuration;

        Assert.Equal(expected, configuration.ServerUrl);
    }

    private sealed class StubEnvironment
        : global::DependencyModules.Runtime.Interfaces.IModuleEnvironment
    {
        public StubEnvironment(string environmentName)
        {
            EnvironmentName = environmentName;
        }

        public string EnvironmentName { get; }

        public string? Value(string name) => null;
    }

    #endregion
}
