using Azure.Messaging.ServiceBus;
using Hardened.Functions.Testing.Containers;
using Xunit;

namespace Hardened.IntegrationTests.AzureEvents.Host.Tests;

/// <summary>
/// The events fixture served by the real Functions host, with the topic on the real Service Bus
/// emulator.
/// </summary>
/// <remarks>
/// One set of containers per class, for the reason the queue fixture's host tests give, and the
/// same trait: these need Docker and four pulled images, and fail rather than skip without them.
/// </remarks>
[Trait("Category", "Simulator")]
[Fixture<HostImageTests.FunctionApp>]
public sealed class HostImageTests
{
    private readonly FunctionApp _app;

    public HostImageTests(FunctionApp app)
    {
        _app = app;
    }

    /// <summary>
    /// Four triggers, four functions, all indexed from the generated provider - including the
    /// Event Grid function no emulator drives and the timer whose schedule is an app setting.
    /// </summary>
    [VerifyTest]
    public async Task TheHostIndexesEveryFunctionTheProviderDeclares(
        CancellationToken cancellationToken
    )
    {
        var log = await _app.Simulator.HostLogContaining(
            "Found the following functions:",
            cancellationToken: cancellationToken
        );

        const string prefix = "Host.Functions.";

        // A line under the heading is the prefix and the name and nothing else; a later log line
        // that happens to mention a function's category carries more, and is not the list.
        var indexed = log.Split('\n')
            .Select(line => line.TrimEnd('\r'))
            .Where(line => line.Contains(prefix, StringComparison.Ordinal))
            .Select(line =>
                line.Substring(line.IndexOf(prefix, StringComparison.Ordinal) + prefix.Length)
                    .Trim()
            )
            .Where(name =>
                name.Length > 0
                && name.All(character => char.IsLetterOrDigit(character) || character == '_')
            )
            .Distinct()
            .Order(StringComparer.Ordinal)
            .ToArray();

        Assert.Equal(
            ["Event", "Queue_orders_new", "Timer_nightly_rollup", "Topic_order_events"],
            indexed
        );
    }

    /// <summary>
    /// The whole deployed path for a topic: a message published to it, delivered to the
    /// subscription the application named, received by the host's Service Bus extension, bound
    /// through the extension's converter, run through the generated executor and shim, forked by
    /// the batch filter, routed as a topic rather than a queue, and reported on the container's
    /// output.
    /// </summary>
    [VerifyTest]
    public async Task AMessagePublishedToTheTopicReachesTheTopicHandler(
        CancellationToken cancellationToken
    )
    {
        await _app.Publish(
            EventsHostSimulator.Topic,
            """{"id":"host-t-1","quantity":2}""",
            cancellationToken
        );

        var observed = await _app.Simulator.Observed.WaitFor(
            one => one.Has("id", "host-t-1"),
            cancellationToken: cancellationToken
        );

        Assert.Equal("topic", observed.Get("kind"));

        await _app.Simulator.HostLogContaining(
            "Executed 'Functions.Topic_order_events' (Succeeded",
            cancellationToken: cancellationToken
        );
    }

    /// <summary>
    /// The queue beside the topic, in the same function app, routing to its own handler.
    /// </summary>
    [VerifyTest]
    public async Task AMessagePublishedToTheQueueReachesTheQueueHandler(
        CancellationToken cancellationToken
    )
    {
        await _app.Publish(
            EventsHostSimulator.Queue,
            """{"id":"host-q-1","quantity":1}""",
            cancellationToken
        );

        var observed = await _app.Simulator.Observed.WaitFor(
            one => one.Has("id", "host-q-1"),
            cancellationToken: cancellationToken
        );

        Assert.Equal("queue", observed.Get("kind"));

        await _app.Simulator.HostLogContaining(
            "Executed 'Functions.Queue_orders_new' (Succeeded",
            cancellationToken: cancellationToken
        );
    }

    public sealed class FunctionApp : ITestFixture<FunctionApp>
    {
        public EventsHostSimulator Simulator { get; } =
            new(ApplicationOutput.Of("Hardened.IntegrationTests.AzureEvents.SUT"));

        private ServiceBusClient? _client;

        public static async ValueTask<FunctionApp> StartAsync(TestFixtureContext context)
        {
            var app = new FunctionApp();

            try
            {
                await app.Simulator.StartAsync(context.CancellationToken);

                app._client = new ServiceBusClient(app.Simulator.PublisherConnectionString);

                return app;
            }
            catch
            {
                await app.DisposeAsync();
                throw;
            }
        }

        /// <summary>Publishes one JSON message to a queue or a topic, as an application would.</summary>
        public async Task Publish(string entity, string body, CancellationToken cancellationToken)
        {
            await using var sender = _client!.CreateSender(entity);

            await sender.SendMessageAsync(
                new ServiceBusMessage(body) { ContentType = "application/json" },
                cancellationToken
            );
        }

        public async ValueTask DisposeAsync()
        {
            if (_client != null)
            {
                await _client.DisposeAsync();
            }

            await Simulator.DisposeAsync();
        }
    }
}
