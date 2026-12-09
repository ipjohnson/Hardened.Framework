using System.Text.Json;
using Hardened.Functions.Testing.Containers;
using Xunit;

namespace Hardened.IntegrationTests.Rie.Tests;

/// <summary>
/// The HTTP fixture inside the Lambda base image. Web-shaped, so the proxy response the
/// invocation returns is the whole observation.
/// </summary>
[Trait("Category", "Simulator")]
[Fixture<Function>]
public sealed class LambdaHttpImageTests
{
    private static string Event(string method, string path, string body = "") =>
        $$"""
            {"version":"2.0","rawPath":"{{path}}","rawQueryString":"",
             "headers":{"content-type":"application/json"},
             "requestContext":{"domainName":"apigateway.test","http":{"method":"{{method}}","path":"{{path}}","protocol":"HTTP/1.1","sourceIp":"203.0.113.7"} },
             "body":{{JsonSerializer.Serialize(body)}},"isBase64Encoded":false}
            """;

    [VerifyTest]
    public async Task AGetIsRoutedAndItsPathTokenBound(
        Function function,
        CancellationToken cancellationToken
    )
    {
        var result = await function.Emulator.InvokeAsync(
            Event("GET", "/orders/o-1"),
            cancellationToken
        );

        Assert.False(result.Failed, result.Body);

        using var proxy = JsonDocument.Parse(result.Body);

        Assert.Equal(200, proxy.RootElement.GetProperty("statusCode").GetInt32());

        using var order = JsonDocument.Parse(proxy.RootElement.GetProperty("body").GetString()!);

        Assert.Equal("o-1", order.RootElement.GetProperty("id").GetString());
        Assert.Equal(7, order.RootElement.GetProperty("quantity").GetInt32());
    }

    [VerifyTest]
    public async Task APostBindsItsBody(Function function, CancellationToken cancellationToken)
    {
        var result = await function.Emulator.InvokeAsync(
            Event("POST", "/orders", """{"id":"o-2","quantity":3}"""),
            cancellationToken
        );

        using var proxy = JsonDocument.Parse(result.Body);
        using var order = JsonDocument.Parse(proxy.RootElement.GetProperty("body").GetString()!);

        Assert.Equal("o-2", order.RootElement.GetProperty("id").GetString());
        Assert.Equal(3, order.RootElement.GetProperty("quantity").GetInt32());
    }

    /// <summary>
    /// A 404 is an answer, not a failed invocation: the caller is on an HTTP connection and gets the
    /// status the application chose, which is the web-shaped failure policy end to end.
    /// </summary>
    [VerifyTest]
    public async Task AnUnmatchedPathIsAnsweredWith404(
        Function function,
        CancellationToken cancellationToken
    )
    {
        var result = await function.Emulator.InvokeAsync(
            Event("GET", "/nothing-here"),
            cancellationToken
        );

        Assert.False(result.Failed, result.Body);

        using var proxy = JsonDocument.Parse(result.Body);

        Assert.Equal(404, proxy.RootElement.GetProperty("statusCode").GetInt32());
    }

    public sealed class Function : ITestFixture<Function>
    {
        public LambdaRuntimeInterfaceEmulator Emulator { get; } =
            new(
                ApplicationOutput.Of("Hardened.IntegrationTests.RieLambdaHttp.SUT"),
                "Hardened.IntegrationTests.RieLambdaHttp.SUT"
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
