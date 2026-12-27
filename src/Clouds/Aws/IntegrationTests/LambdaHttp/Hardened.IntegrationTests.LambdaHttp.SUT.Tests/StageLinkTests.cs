using System.Text;
using System.Text.Json;
using Amazon.Lambda.Core;
using Hardened.Aws.Lambda.Runtime.Hosting;
using Hardened.Shared.Runtime.Application;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Hardened.IntegrationTests.LambdaHttp.SUT.Tests;

/// <summary>
/// A <c>Location</c> built from a generated link, from a function behind an API Gateway stage.
/// </summary>
/// <remarks>
/// <para>
/// The adapter removes a named stage from the path on the <c>execute-api</c> host, so the route
/// matches under every stage. The client still called <c>/prod/orders/created</c>, and a
/// <c>Location</c> without the stage sends it to a path that does not exist.
/// </para>
/// <para>
/// Hand-built events rather than <c>ITestWebApp</c>, because the test host sends no stage. The
/// container is started first, as <c>HardenedLambdaBootstrap</c> starts it before the first
/// invocation.
/// </para>
/// </remarks>
public class StageLinkTests
{
    private const string ExecuteApi = "abcdefgh.execute-api.us-east-1.amazonaws.com";

    [VerifyTest]
    [Row(ExecuteApi, "prod", "/prod/orders/created", "/prod/orders/o-9")]
    [Row(ExecuteApi, "$default", "/orders/created", "/orders/o-9")]
    [Row("api.example.com", "prod", "/orders/created", "/orders/o-9")]
    public async Task ACreatedLocationCarriesTheStageTheClientCalled(
        string domainName,
        string stage,
        string rawPath,
        string expected,
        IServiceProvider provider
    )
    {
        var response = await Invoke(
            provider,
            $$$"""
            {"version":"2.0","rawPath":"{{{rawPath}}}",
             "headers":{"content-type":"application/json"},
             "requestContext":{"domainName":"{{{domainName}}}","stage":"{{{stage}}}",
               "http":{"method":"POST","path":"{{{rawPath}}}","protocol":"HTTP/1.1",
                 "sourceIp":"203.0.113.7"}},
             "body":"{\"id\":\"o-9\",\"quantity\":2}","isBase64Encoded":false}
            """
        );

        Assert.Equal(201, response.GetProperty("statusCode").GetInt32());
        Assert.Equal(expected, Header(response, "headers", "Location"));
    }

    /// <summary>
    /// A REST API's <c>path</c> never carries the stage, but the client's URL on the
    /// <c>execute-api</c> host does.
    /// </summary>
    [VerifyTest]
    [Row(ExecuteApi, "/prod/orders/o-9")]
    [Row("api.example.com", "/orders/o-9")]
    public async Task ARestApiLocationCarriesTheStageTheClientCalled(
        string domainName,
        string expected,
        IServiceProvider provider
    )
    {
        var response = await Invoke(
            provider,
            $$$"""
            {"resource":"/{proxy+}","path":"/orders/created","httpMethod":"POST",
             "headers":{"Content-Type":"application/json"},
             "requestContext":{"domainName":"{{{domainName}}}","stage":"prod",
               "path":"/prod/orders/created","identity":{"sourceIp":"203.0.113.7"}},
             "body":"{\"id\":\"o-9\",\"quantity\":2}","isBase64Encoded":false}
            """
        );

        Assert.Equal(201, response.GetProperty("statusCode").GetInt32());
        Assert.Equal(expected, Header(response, "multiValueHeaders", "Location"));
    }

    private static async Task<JsonElement> Invoke(IServiceProvider provider, string json)
    {
        await ApplicationLogic.Start(provider, null);

        var output = await provider
            .GetRequiredService<LambdaInvocationHandler>()
            .Invoke(new MemoryStream(Encoding.UTF8.GetBytes(json)), new Context());

        using var document = await JsonDocument.ParseAsync(output);

        return document.RootElement.Clone();
    }

    private static string? Header(JsonElement response, string collection, string name)
    {
        foreach (var header in response.GetProperty(collection).EnumerateObject())
        {
            if (string.Equals(header.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                return header.Value.ValueKind == JsonValueKind.Array
                    ? header.Value[0].GetString()
                    : header.Value.GetString();
            }
        }

        return null;
    }

    private sealed class Context : ILambdaContext
    {
        public string AwsRequestId => "integration";
        public IClientContext ClientContext => null!;
        public string FunctionName => "orders";
        public string FunctionVersion => "$LATEST";
        public ICognitoIdentity Identity => null!;
        public string InvokedFunctionArn => "arn:aws:lambda:us-east-1:123456789012:function:orders";
        public ILambdaLogger Logger => null!;
        public string LogGroupName => "/aws/lambda/orders";
        public string LogStreamName => "test";
        public int MemoryLimitInMB => 512;
        public TimeSpan RemainingTime => TimeSpan.FromSeconds(30);
    }
}
