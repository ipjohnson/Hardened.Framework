using Amazon.Lambda.APIGatewayEvents;
using Hardened.Aws.Lambda.Http;
using Hardened.Aws.Lambda.Runtime.Execution;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Testing.Conformance;
using Xunit;

namespace Hardened.Aws.Lambda.Runtime.Conformance.Tests;

/// <summary>
/// The Lambda HTTP request from an API Gateway HTTP API, held to the web-shaped profile: all
/// twenty-six assertions.
/// </summary>
/// <remarks>
/// The full profile rather than the payload subset, because this transport really does carry a
/// query string and a cookie header and can be asked about both. That is the whole distinction the
/// split encodes - it is about what the transport carried, not about how much of the pipeline the
/// adapter happens to use.
/// </remarks>
public class LambdaHttpRequestConformanceTests : ExecutionRequestConformanceTests
{
    protected override IExecutionRequestConformanceAdapter Adapter { get; } =
        new LambdaHttpConformanceAdapter("Lambda HTTP", "api.example.test");

    /// <summary>
    /// An HTTP API has decoded the path already, so it reaches the router as API Gateway sent it.
    /// A client's <c>%2541</c> arrives as <c>%41</c>, and decoding that again would make it
    /// <c>A</c>.
    /// </summary>
    [Fact]
    public void ThePathIsLeftAsTheHttpApiDeliveredIt()
    {
        Assert.Equal("/notices/%41", Create(s => s.Path = "/notices/%41").Path);
        Assert.Equal("/notices/a b", Create(s => s.Path = "/notices/a b").Path);
    }

    [Theory]
    [InlineData("abcdefgh.execute-api.us-east-1.amazonaws.com")]
    [InlineData("api.example.com")]
    [InlineData(null)]
    public void AHostThatIsNotAFunctionUrlsLeavesThePathAlone(string? domainName)
    {
        var request = new LambdaHttpConformanceAdapter("Lambda HTTP", domainName).CreateRequest(
            new ConformanceRequestSpec { Path = "/notices/caf%C3%A9" }
        );

        Assert.Equal("/notices/caf%C3%A9", request.Path);
    }
}

/// <summary>
/// The Lambda HTTP request from a function URL, held to the web-shaped profile.
/// </summary>
/// <remarks>
/// The same request class as an HTTP API's, told apart by the host. Enrolled on its own because
/// its path is decoded, and every <c>Clone</c> assertion has to hold on that path too.
/// </remarks>
public class LambdaFunctionUrlRequestConformanceTests : ExecutionRequestConformanceTests
{
    protected override IExecutionRequestConformanceAdapter Adapter { get; } =
        new LambdaHttpConformanceAdapter(
            "Lambda function URL",
            "abcdefgh.lambda-url.us-east-1.on.aws"
        );

    [Fact]
    public void AMultiByteCharacterIsDecoded()
    {
        Assert.Equal("/notices/café", Create(s => s.Path = "/notices/caf%C3%A9").Path);
    }

    [Fact]
    public void AnEscapedSpaceIsASpace()
    {
        Assert.Equal("/notices/a b", Create(s => s.Path = "/notices/a%20b").Path);
    }

    /// <summary>
    /// The one escape the decoder leaves, as Kestrel leaves it.
    /// </summary>
    [Fact]
    public void AnEscapedSeparatorStaysEncoded()
    {
        Assert.Equal("/notices/a%2Fb", Create(s => s.Path = "/notices/a%2Fb").Path);
    }

    /// <summary>
    /// A clone keeps the decoded path rather than decoding it a second time.
    /// </summary>
    [Fact]
    public void ACloneDoesNotDecodeAgain()
    {
        var request = Create(s => s.Path = "/notices/a%2520b");

        Assert.Equal("/notices/a%20b", request.Path);
        Assert.Equal("/notices/a%20b", request.Clone().Path);
    }

    [Fact]
    public void AClonesPathIsUsedAsGiven()
    {
        var request = Create(s => s.Path = "/notices/a%20b");

        Assert.Equal("/other/a%20b", request.Clone(path: "/other/a%20b").Path);
    }
}

/// <summary>
/// Builds the proxy event the front door would have sent and hands it to the real request,
/// nothing else. Anything the mapping gets wrong reaches the assertions rather than being
/// smoothed over here.
/// </summary>
/// <remarks>
/// <c>requestContext.domainName</c> is what tells a function URL from an HTTP API, so it is the
/// one thing the two enrolments set differently.
/// </remarks>
internal sealed class LambdaHttpConformanceAdapter(string transportName, string? domainName)
    : IExecutionRequestConformanceAdapter
{
    public string TransportName => transportName;

    public IExecutionRequest CreateRequest(ConformanceRequestSpec spec)
    {
        var proxy = new APIGatewayHttpApiV2ProxyRequest
        {
            RawPath = spec.Path,
            Version = "2.0",
            Headers = new Dictionary<string, string>(
                spec.Headers,
                StringComparer.OrdinalIgnoreCase
            ),
            RequestContext = new APIGatewayHttpApiV2ProxyRequest.ProxyRequestContext
            {
                Http = new APIGatewayHttpApiV2ProxyRequest.HttpDescription
                {
                    Method = spec.Method,
                    Path = spec.Path,
                    Protocol = "HTTP/1.1",
                    SourceIp = "203.0.113.7",
                },
                DomainName = domainName,
            },
        };

        // Payload format 2.0 carries queryStringParameters already percent-decoded, so they
        // go across as themselves. Encoding them here would be testing this file's encoder
        // rather than the request's decoding, and the suite asserts a "+" in a timestamp and a
        // trailing "=" in base64 survive - which they do because nothing decodes twice.
        if (spec.QueryString.Count > 0)
        {
            proxy.QueryStringParameters = new Dictionary<string, string>(spec.QueryString);
        }

        // Payload format 2.0 carries cookies as their own array rather than a Cookie header,
        // and omits the field entirely when there are none - which is the null the request
        // turns into an empty list.
        if (spec.Cookies.Count > 0)
        {
            proxy.Cookies = spec.Cookies.ToArray();
        }

        var body = spec.Body == null ? Stream.Null : new MemoryStream(spec.Body);

        return new LambdaHttpRequest(proxy, body);
    }
}
