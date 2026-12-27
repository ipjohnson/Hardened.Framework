using DependencyModules.Testing.Attributes;
using Hardened.IntegrationTests.CloudRunQueue.SUT;
using VerificationGlue.Mocks;

namespace Hardened.IntegrationTests.CloudRunQueue.SUT.Tests;

/// <summary>
/// An enum in a message, sent through a Pub/Sub push.
/// </summary>
/// <remarks>
/// The function reads an enum only as the string its application publishes, so this fails if the
/// delivery writes the number.
/// </remarks>
public class EnumWireTests
{
    [VerifyTest]
    public async Task AnEnumIsSentAsItsStringAndBinds(
        CloudRunQueueApp.Queues queues,
        [Mock] IOrderStore store
    )
    {
        await queues.Orders(new Order { Id = "e-1", Speed = Speed.Rush });

        store
            .Received()
            .Place(Arg.Is<Order>(order => order.Id == "e-1" && order.Speed == Speed.Rush));
    }
}
