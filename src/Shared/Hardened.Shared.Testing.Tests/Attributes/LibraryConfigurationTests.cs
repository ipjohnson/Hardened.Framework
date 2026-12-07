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
[HardenedTestEntryPoint(typeof(OrdersLibrary))]
public partial class LibraryConfigurationTests
{
    [VerifyTest]
    public void ALibraryTestReadsTheModelsDefault(IOptions<IOrdersOptions> options)
    {
        options.Value.QueueName.Should().Be("orders");
    }

    [VerifyTest]
    [EnvironmentValue("ORDERS_QUEUE_NAME", "orders-test")]
    public void ALibraryTestReadsTheModelFromTheTestsEnvironment(IOptions<IOrdersOptions> options)
    {
        options.Value.QueueName.Should().Be("orders-test");
    }

    [VerifyTest]
    public void TheConfigurationManagerReturnsTheSameModel(
        IOptions<IOrdersOptions> options,
        IConfigurationManager configuration
    )
    {
        options.Value.Should().BeSameAs(configuration.GetConfiguration<IOrdersOptions>());
    }
}
