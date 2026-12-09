using DependencyModules.Runtime;
using Hardened.Azure.Functions.EventHubs;
using Hardened.Azure.Functions.ServiceBus;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.RequestFilter;
using Hardened.Requests.Runtime.Execution;
using Hardened.Requests.Runtime.Filters;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hardened.Azure.Functions.Runtime.Tests;

/// <summary>
/// The trigger modules import <c>AddBatchExecutionFilter</c> with <c>[ImportServices]</c>, so
/// applying two of them registers the filter once.
/// </summary>
public class BatchFilterImportTests
{
    [VerifyTest]
    public void TwoBatchedTriggerModulesPutOneBatchFilterInEachChain()
    {
        var services = new ServiceCollection();

        services.AddModules(new ServiceBusModule(), new EventHubsModule());

        var registry = services.BuildServiceProvider().GetRequiredService<IGlobalFilterRegistry>();

        foreach (var handler in new[] { Handler("QUEUE", "/orders"), Handler("STREAM", "/clicks") })
        {
            Assert.Single(
                registry.GetFilters(handler),
                filter => filter.Name == nameof(BatchExecutionFilter)
            );
        }
    }

    private static IExecutionRequestHandlerInfo Handler(string method, string path) =>
        new ExecutionRequestHandlerInfo(path, method, typeof(BatchFilterImportTests), "Invoke");
}
