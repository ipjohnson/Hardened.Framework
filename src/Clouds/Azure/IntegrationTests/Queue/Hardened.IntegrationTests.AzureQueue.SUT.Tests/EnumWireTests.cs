using DependencyModules.Testing.Attributes;
using Hardened.IntegrationTests.AzureQueue.SUT;
using VerificationGlue.Mocks;

namespace Hardened.IntegrationTests.AzureQueue.SUT.Tests;

/// <summary>
/// An enum in a message, sent through the pipeline delivery here and the worker's trigger data in the linked copy.
/// </summary>
/// <remarks>
/// The function reads an enum only as the string its application publishes, so this fails if the
/// delivery writes the number.
/// </remarks>
public class EnumWireTests
{
    [VerifyTest]
    public async Task AnEnumIsSentAsItsStringAndBinds(
        AzureQueueTestApp.Queues queues,
        [Mock] IOrderStore store
    )
    {
        await queues.Orders(new Order { Id = "e-1", Speed = Speed.Rush });

        store
            .Received()
            .Place(Arg.Is<Order>(order => order.Id == "e-1" && order.Speed == Speed.Rush));
    }
}
