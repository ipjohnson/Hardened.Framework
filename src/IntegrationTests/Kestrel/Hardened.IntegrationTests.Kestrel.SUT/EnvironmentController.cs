using Hardened.Shared.Runtime.Application;
using Hardened.Web.Runtime.Attributes;

namespace Hardened.IntegrationTests.Kestrel.SUT;

public class EnvironmentController
{
    [Get("/environment")]
    public string Name(IHardenedEnvironment environment) => environment.Name;
}
