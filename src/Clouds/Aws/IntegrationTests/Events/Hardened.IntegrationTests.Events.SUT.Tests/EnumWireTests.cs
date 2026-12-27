using System.Text;
using Amazon.Lambda.Core;
using DependencyModules.Testing.Attributes;
using Hardened.Aws.Lambda.Runtime.Hosting;
using Hardened.Functions.Testing;
using Hardened.IntegrationTests.Events.SUT;
using Microsoft.Extensions.DependencyInjection;
using VerificationGlue.Mocks;

namespace Hardened.IntegrationTests.Events.SUT.Tests;

/// <summary>
/// An enum in a queue message, sent as the string a publisher sends.
/// </summary>
/// <remarks>
/// A function bound an enum only from its number, and both deliveries wrote the number. So a test
/// through the façade passed while every message a publisher sent was refused. Since the function
/// now reads only the string, the façade tests here fail if a delivery writes the number.
/// </remarks>
public class EnumWireTests
{
    [VerifyTest]
    public async Task AnEnumInAnSqsBodyBindsFromItsString(
        IServiceProvider provider,
        [Mock] ITriggerLog log
    )
    {
        var body = """{\"id\":\"r-1\",\"speed\":\"rush\"}""";

        await provider
            .GetRequiredService<LambdaInvocationHandler>()
            .Invoke(
                new MemoryStream(
                    Encoding.UTF8.GetBytes(
                        $$"""
                        {"Records":[{"messageId":"m-1","receiptHandle":"r-1","body":"{{body}}",
                         "eventSource":"aws:sqs",
                         "eventSourceARN":"arn:aws:sqs:us-east-1:123456789012:orders-rush",
                         "awsRegion":"us-east-1"}]}
                        """
                    )
                ),
                new Context()
            );

        log.Received().Record("rush:r-1:Rush");
    }

    [VerifyTest]
    public async Task TheEnvelopeDeliverySendsAnEnumAsItsString(
        EventsTestApp.Queues queues,
        [Mock] ITriggerLog log
    )
    {
        await queues.OrdersRush(new Order { Id = "r-2", Speed = Speed.Rush });

        log.Received().Record("rush:r-2:Rush");
    }

    [VerifyTest]
    [PipelineDelivery]
    public async Task ThePipelineDeliverySendsAnEnumAsItsString(
        EventsTestApp.Queues queues,
        [Mock] ITriggerLog log
    )
    {
        await queues.OrdersRush(new Order { Id = "r-3", Speed = Speed.Rush });

        log.Received().Record("rush:r-3:Rush");
    }

    private sealed class Context : ILambdaContext
    {
        public string AwsRequestId => "integration";
        public IClientContext ClientContext => null!;
        public string FunctionName => "events-function";
        public string FunctionVersion => "$LATEST";
        public ICognitoIdentity Identity => null!;
        public string InvokedFunctionArn =>
            "arn:aws:lambda:us-east-1:123456789012:function:events-function";
        public ILambdaLogger Logger => null!;
        public string LogGroupName => "/aws/lambda/events-function";
        public string LogStreamName => "test";
        public int MemoryLimitInMB => 512;
        public TimeSpan RemainingTime => TimeSpan.FromSeconds(30);
    }
}
