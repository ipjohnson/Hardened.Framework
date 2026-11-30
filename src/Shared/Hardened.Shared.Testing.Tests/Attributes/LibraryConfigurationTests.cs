using Hardened.Shared.Runtime.Configuration;
using Hardened.Shared.Testing.Attributes;
using Hardened.Shared.Testing.Tests.Infrastructure;
using Microsoft.Extensions.Options;

namespace Hardened.Shared.Testing.Tests.Attributes;

/// <summary>
/// A library's tests read the library's own configuration model. The library names no host, so
/// <c>HardenedCoreModule</c> reaches the container only because <c>[HardenedTestEntryPoint]</c>
/// loads it.
/// </summary>
/// <remarks>
/// <c>IOrdersOptions</c> is written by the library generator, and VerificationGlue's generator
/// cannot see another generator's output. It copies an unresolved parameter type as written into
/// the registration it generates, so the parameters name the type from <c>global::</c> for that
/// copy to compile.
/// </remarks>
[HardenedTestEntryPoint(typeof(OrdersLibrary))]
public partial class LibraryConfigurationTests
{
    [VerifyTest]
    public void ALibraryTestReadsTheModelsDefault(
        IOptions<global::Hardened.Shared.Testing.Tests.Infrastructure.IOrdersOptions> options
    )
    {
        Verify(options.Value.QueueName == "orders");
    }

    [VerifyTest]
    [EnvironmentValue("ORDERS_QUEUE_NAME", "orders-test")]
    public void ALibraryTestReadsTheModelFromTheTestsEnvironment(
        IOptions<global::Hardened.Shared.Testing.Tests.Infrastructure.IOrdersOptions> options
    )
    {
        Verify(options.Value.QueueName == "orders-test");
    }

    [VerifyTest]
    public void TheConfigurationManagerReturnsTheSameModel(
        IOptions<global::Hardened.Shared.Testing.Tests.Infrastructure.IOrdersOptions> options,
        IConfigurationManager configuration
    )
    {
        Verify(ReferenceEquals(options.Value, configuration.GetConfiguration<IOrdersOptions>()));
    }
}
