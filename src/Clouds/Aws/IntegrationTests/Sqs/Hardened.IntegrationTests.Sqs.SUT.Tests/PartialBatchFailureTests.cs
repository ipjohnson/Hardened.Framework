using System.Text;
using System.Text.Json;
using Amazon.Lambda.Core;
using Hardened.Aws.Lambda.Runtime.Hosting;
using Hardened.IntegrationTests.Sqs.SUT;
using Hardened.Shared.Runtime.Application;
using Microsoft.Extensions.DependencyInjection;
using VerificationGlue.Mocks;
using Xunit;

namespace Hardened.IntegrationTests.Sqs.SUT.Tests;

/// <summary>
/// The same handlers under a mapping deployed with <c>ReportBatchItemFailures</c>.
///
/// <para>
/// The pair of applications is the assertion. <c>SqsTestApp</c> and <c>PartialFailureApp</c> serve
/// identical handlers and differ only in whether the deployment said it reports individual
/// failures, so what changes between these tests and <see cref="QueueTests"/> is entirely the
/// failure policy - not the code, not the payload, not the route.
/// </para>
/// <para>
/// <b>Built by hand rather than through [ModuleTest], and this is the case that shows why.</b>
/// The harness resolves one application per container, and a second entry point declared on a class
/// is added to the assembly's rather than replacing it - so both applications' handler tables land
/// in one container and dispatch becomes ambiguous. A test assembly comparing two deployments of
/// one codebase is the one shape that has to build its own.
/// </para>
/// </summary>
public class PartialBatchFailureTests : IDisposable
{
    private readonly ServiceProvider _provider;
    private readonly IOrderStore _store = Mock.Of<IOrderStore>();

    public PartialBatchFailureTests()
    {
        _provider = new PartialFailureApp().CreateServiceProvider(
            new EnvironmentImpl(null),
            (_, services) => services.AddSingleton(_store),
            builder => { }
        );
    }

    public void Dispose() => _provider.Dispose();

    private void Refuse(string id) =>
        _store
            .When(one => one.Place(Arg.Is<Order>(order => order.Id == id)))
            .Do(_ => throw new InvalidOperationException("refused " + id));

    private async Task<string[]> Invoke(params string[] ids)
    {
        var records = ids.Select(
            (id, index) =>
                $$"""
                    {
                      "messageId":"m-{{id}}",
                      "receiptHandle":"r{{index}}",
                      "body":"{\"id\":\"{{id}}\",\"quantity\":1}",
                      "eventSource":"aws:sqs",
                      "eventSourceARN":"arn:aws:sqs:us-east-1:123456789012:orders-new",
                      "awsRegion":"us-east-1"
                    }
                    """
        );

        var payload = "{\"Records\":[" + string.Join(",", records) + "]}";

        var output = await _provider
            .GetRequiredService<LambdaInvocationHandler>()
            .Invoke(new MemoryStream(Encoding.UTF8.GetBytes(payload)), new Context());

        using var report = JsonDocument.Parse(new StreamReader(output).ReadToEnd());

        return report
            .RootElement.GetProperty("batchItemFailures")
            .EnumerateArray()
            .Select(entry => entry.GetProperty("itemIdentifier").GetString()!)
            .ToArray();
    }

    /// <summary>
    /// Every message succeeded. An empty list is the report, not an absent one: SQS reads it as
    /// "delete all of them".
    /// </summary>
    [VerifyTest]
    public async Task ASuccessfulBatchReportsNoFailures()
    {
        Assert.Empty(await Invoke("a-1", "a-2"));
    }

    /// <summary>
    /// The invocation succeeds and names the one message that did not. Without this the whole batch
    /// would be redelivered, including the messages that were handled.
    /// </summary>
    [VerifyTest]
    public async Task OnlyTheFailedMessageIsReported()
    {
        Refuse("a-2");

        Assert.Equal(["m-a-2"], await Invoke("a-1", "a-2", "a-3"));
    }

    /// <summary>
    /// Stopping at the first failure would leave the rest unhandled and unreported, and SQS would
    /// delete them as successfully processed.
    /// </summary>
    [VerifyTest]
    public async Task EveryMessageIsStillAttemptedAfterOneFails()
    {
        Refuse("a-1");

        Assert.Equal(["m-a-1"], await Invoke("a-1", "a-2", "a-3"));

        _store.Received(3).Place(Arg.Any<Order>());
    }

    [VerifyTest]
    public async Task SeveralFailuresAreAllReported()
    {
        Refuse("a-1");
        Refuse("a-3");

        Assert.Equal(["m-a-1", "m-a-3"], await Invoke("a-1", "a-2", "a-3"));
    }

    /// <summary>
    /// Every message failing is still a successful invocation with a full report, rather than a
    /// throw. Failing here would redeliver the batch through the invocation-level path as well,
    /// which is the same messages counted twice against the redrive policy.
    /// </summary>
    [VerifyTest]
    public async Task AWhollyFailedBatchReportsEveryMessage()
    {
        Refuse("a-1");
        Refuse("a-2");

        Assert.Equal(["m-a-1", "m-a-2"], await Invoke("a-1", "a-2"));
    }

    private sealed class Context : ILambdaContext
    {
        public string AwsRequestId => "integration";
        public IClientContext ClientContext => null!;
        public string FunctionName => "orders-function";
        public string FunctionVersion => "$LATEST";
        public ICognitoIdentity Identity => null!;
        public string InvokedFunctionArn => "arn:aws:lambda:us-east-1:123456789012:function:orders";
        public ILambdaLogger Logger => null!;
        public string LogGroupName => "/aws/lambda/orders";
        public string LogStreamName => "stream";
        public int MemoryLimitInMB => 512;
        public TimeSpan RemainingTime => TimeSpan.FromSeconds(30);
    }
}
