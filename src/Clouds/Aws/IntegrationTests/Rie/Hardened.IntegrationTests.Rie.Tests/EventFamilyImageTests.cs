using Hardened.Functions.Testing.Containers;
using Xunit;

namespace Hardened.IntegrationTests.Rie.Tests;

/// <summary>
/// The event family fixture inside the Lambda base image: four sources, three adapters, and the
/// peek choosing between them in the real runtime.
/// </summary>
[Trait("Category", "Simulator")]
[Fixture<Function>]
public sealed class EventFamilyImageTests
{
    private static Task<Observation> Observed(
        LambdaRuntimeInterfaceEmulator emulator,
        string entry,
        CancellationToken cancellationToken
    ) =>
        emulator.Observed.WaitFor(
            one => one.Has("entry", entry),
            cancellationToken: cancellationToken
        );

    [VerifyTest]
    public async Task AQueueMessageReachesTheQueueHandler(
        Function function,
        CancellationToken cancellationToken
    )
    {
        var result = await function.Emulator.InvokeAsync(
            """
            {"Records":[{"messageId":"m-q-1","receiptHandle":"r","body":"{\"id\":\"q-1\",\"quantity\":1}",
              "eventSource":"aws:sqs","eventSourceARN":"arn:aws:sqs:us-east-1:123456789012:orders-new","awsRegion":"us-east-1"}]}
            """,
            cancellationToken
        );

        Assert.False(result.Failed, result.Body);
        await Observed(function.Emulator, "queue:q-1", cancellationToken);
    }

    [VerifyTest]
    public async Task ANotificationReachesTheTopicHandler(
        Function function,
        CancellationToken cancellationToken
    )
    {
        var result = await function.Emulator.InvokeAsync(
            """
            {"Records":[{"EventVersion":"1.0","EventSource":"aws:sns",
              "EventSubscriptionArn":"arn:aws:sns:us-east-1:123456789012:order-events:sub-0",
              "Sns":{"Type":"Notification","MessageId":"t-1","TopicArn":"arn:aws:sns:us-east-1:123456789012:order-events",
                     "Message":"{\"id\":\"t-1\",\"quantity\":1}"}}]}
            """,
            cancellationToken
        );

        Assert.False(result.Failed, result.Body);
        await Observed(function.Emulator, "topic:t-1", cancellationToken);
    }

    [VerifyTest]
    public async Task AScheduledInvocationReachesTheTimerHandler(
        Function function,
        CancellationToken cancellationToken
    )
    {
        var result = await function.Emulator.InvokeAsync(
            """
            {"version":"0","id":"nightly-fired","detail-type":"Scheduled Event","source":"aws.events",
             "account":"123456789012","time":"2026-01-01T00:00:00Z","region":"us-east-1",
             "resources":["arn:aws:events:us-east-1:123456789012:rule/nightly-rollup"],"detail":{}}
            """,
            cancellationToken
        );

        Assert.False(result.Failed, result.Body);
        await Observed(function.Emulator, "timer:nightly-rollup", cancellationToken);
    }

    [VerifyTest]
    public async Task ABusEventReachesTheEventHandler(
        Function function,
        CancellationToken cancellationToken
    )
    {
        var result = await function.Emulator.InvokeAsync(
            """
            {"version":"0","id":"e-1-event","detail-type":"OrderPlaced","source":"com.acme.orders",
             "account":"123456789012","time":"2026-01-01T00:00:00Z","region":"us-east-1",
             "resources":[],"detail":{"id":"e-1","quantity":1}}
            """,
            cancellationToken
        );

        Assert.False(result.Failed, result.Body);
        await Observed(function.Emulator, "event:e-1", cancellationToken);
    }

    public sealed class Function : ITestFixture<Function>
    {
        public LambdaRuntimeInterfaceEmulator Emulator { get; } =
            new(
                ApplicationOutput.Of("Hardened.IntegrationTests.RieEvents.SUT"),
                "Hardened.IntegrationTests.RieEvents.SUT"
            );

        public static async ValueTask<Function> StartAsync(TestFixtureContext context)
        {
            var function = new Function();
            await function.Emulator.StartAsync(context.CancellationToken);
            return function;
        }

        public async ValueTask DisposeAsync() => await Emulator.DisposeAsync();
    }
}
