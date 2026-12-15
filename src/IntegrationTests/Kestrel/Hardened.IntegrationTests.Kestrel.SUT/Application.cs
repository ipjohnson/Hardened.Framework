using Hardened.Shared.Runtime.Attributes;
using Hardened.Web.Kestrel.Runtime;
using Hardened.Web.Runtime.DependencyInjection;
using Hardened.Web.Runtime.OpenApi;

namespace Hardened.IntegrationTests.Kestrel.SUT;

/// <summary>
/// The application module. <c>KestrelRuntime</c> in place of <c>AspNetCoreRuntime</c> is the only
/// difference from an ASP.NET-hosted Hardened app — the controllers, filters and generated
/// routing are identical.
/// </summary>
/// <remarks>
/// The reference page is gated on <c>development</c> as the template's is, so
/// <c>EnvironmentTests</c> can see which environment a process started in.
/// </remarks>
[HardenedModule]
[HardenedWebModule]
[KestrelRuntime]
[HardenedOpenApiUi(Environments = "development")]
public partial class Application;
