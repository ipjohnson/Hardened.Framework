using System.Text;
using System.Text.Json;
using Amazon.Lambda.Core;
using DependencyModules.Testing.Attributes;
using Hardened.Aws.Lambda.Runtime.Hosting;
using Hardened.Functions.Testing;
using Hardened.IntegrationTests.Invoke.SUT;
using Microsoft.Extensions.DependencyInjection;
using VerificationGlue.Mocks;
using Xunit;

namespace Hardened.IntegrationTests.Invoke.SUT.Tests;

/// <summary>
/// An enum in an invocation, read and written as the string the application publishes.
/// </summary>
/// <remarks>
/// A function read an enum only as its number, so <c>{"speed":"rush"}</c> failed with
/// <c>JsonException ... Path: $.speed</c>. The façade sent the number, so a test through it passed.
/// </remarks>
public class EnumWireTests
{
    [VerifyTest]
    public async Task ACallersEnumSentAsAStringBinds(
        IServiceProvider provider,
        [Mock] IOrderLog log
    )
    {
        var output = await provider
            .GetRequiredService<LambdaInvocationHandler>()
            .Invoke(
                new MemoryStream(
                    Encoding.UTF8.GetBytes("""{"id":"o-2","quantity":1,"speed":"rush"}""")
                ),
                new Context()
            );

        log.Received().Placed(Arg.Is<OrderRequest>(request => request.Speed == Speed.Rush));

        using var reader = new StreamReader(output);

        Assert.Contains("\"speed\":\"rush\"", await reader.ReadToEndAsync());
    }

    [VerifyTest]
    public void TheFacadeWritesAnEnumAsItsString(IServiceProvider provider)
    {
        var written = JsonSerializer.Serialize(
            new OrderRequest { Id = "o-3", Speed = Speed.Rush },
            MessageJson.For(provider)
        );

        Assert.Contains("\"speed\":\"rush\"", written);
    }

    [VerifyTest]
    public async Task AnEnumSentThroughTheFacadeBindsAndComesBack(
        InvokeTestApp.Invocations invocations,
        [Mock] IOrderLog log
    )
    {
        var receipt = await invocations.Handle(new OrderRequest { Id = "o-4", Speed = Speed.Rush });

        Assert.Equal(Speed.Rush, receipt.Speed);

        log.Received().Placed(Arg.Is<OrderRequest>(request => request.Speed == Speed.Rush));
    }

    private sealed class Context : ILambdaContext
    {
        public string AwsRequestId => "integration";
        public IClientContext ClientContext => null!;
        public string FunctionName => "place-order";
        public string FunctionVersion => "$LATEST";
        public ICognitoIdentity Identity => null!;
        public string InvokedFunctionArn =>
            "arn:aws:lambda:us-east-1:123456789012:function:place-order";
        public ILambdaLogger Logger => null!;
        public string LogGroupName => "/aws/lambda/place-order";
        public string LogStreamName => "test";
        public int MemoryLimitInMB => 512;
        public TimeSpan RemainingTime => TimeSpan.FromSeconds(30);
    }
}
