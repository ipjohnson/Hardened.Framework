using System.Text;
using System.Text.Json;
using Amazon.Lambda.APIGatewayEvents;
using Hardened.Aws.Lambda.Http;
using Hardened.Aws.Lambda.Runtime.Adapters;
using Hardened.Aws.Lambda.Runtime.Execution;
using Hardened.Aws.Lambda.Runtime.Tests.Infrastructure;
using Hardened.Requests.Abstract.Execution;
using Xunit;

namespace Hardened.Aws.Lambda.Runtime.Tests.Adapters;

/// <summary>
/// The two halves the conformance suite does not reach: what the peek recognises, and what comes
/// out the far end.
/// </summary>
public class LambdaHttpAdapterTests
{
    private readonly LambdaHttpAdapter _adapter = new();

    private bool Handles(string json)
    {
        using var payload = new LambdaPayload(Encoding.UTF8.GetBytes(json));

        return _adapter.Handles(payload.Json);
    }

    // ------------------------------------------------------------------ the peek

    [VerifyTest]
    public void RecognisesPayloadFormatTwo()
    {
        Assert.True(
            Handles(
                """
                {"version":"2.0","rawPath":"/orders","requestContext":{"http":{"method":"GET"}}}
                """
            )
        );
    }

    [VerifyTest]
    public void RecognisesPayloadFormatOne()
    {
        Assert.True(Handles(Payloads.RestJson));
    }

    [VerifyTest]
    public void RecognisesALoadBalancer()
    {
        Assert.True(Handles(Payloads.AlbJson));
    }

    /// <summary>
    /// A caller's own payload that happens to name a method, with no front door's context around it.
    /// </summary>
    [VerifyTest]
    public void DeclinesAnHttpMethodWithoutARequestContext()
    {
        Assert.False(Handles("""{"httpMethod":"GET","path":"/orders"}"""));
    }

    [VerifyTest]
    [Row("""{"Records":[{"eventSource":"aws:sqs","body":"{}"}]}""")]
    [Row("""{"Records":[{"EventSource":"aws:sns"}]}""")]
    [Row("""{"widgetContext":{"widgetId":"w1"}}""")]
    [Row("""{"orderId":"abc","quantity":2}""")]
    [Row("{}")]
    public void DeclinesEverythingElse(string json)
    {
        Assert.False(Handles(json));
    }

    /// <summary>
    /// A payload that is not an object at all. Nothing sends one, but the lookup has to answer
    /// rather than throw, because the adapter is asked before anything has vouched for the shape.
    /// </summary>
    [VerifyTest]
    [Row("[]")]
    [Row("\"a string\"")]
    [Row("42")]
    [Row("null")]
    public void DeclinesAPayloadThatIsNotAnObject(string json)
    {
        Assert.False(Handles(json));
    }

    /// <summary>
    /// A caller's own payload with a requestContext of its own, but no http inside it. Declining is
    /// what sends it to the direct-invoke adapter, where it belongs.
    /// </summary>
    [VerifyTest]
    public void DeclinesARequestContextThatIsNotTheGatewaysOwn()
    {
        Assert.False(Handles("""{"requestContext":{"correlationId":"abc","source":"billing"}}"""));
    }

    /// <summary>
    /// An "http" nested deeper inside the caller's own requestContext is not the front door's.
    /// Only a direct property of requestContext counts, which is what the depth check is for.
    /// </summary>
    [VerifyTest]
    public void DeclinesAnHttpBuriedDeeperInsideSomeoneElsesContext()
    {
        Assert.False(
            Handles(
                """{"requestContext":{"upstream":{"http":{"method":"GET"}},"source":"billing"}}"""
            )
        );
    }

    // ------------------------------------------------------------------ the request

    [VerifyTest]
    public void DecodesABase64Body()
    {
        var request = _adapter.CreateRequest(
            Event(body: "eyJpZCI6MX0=", base64: true),
            TestLambdaContext.Instance
        );

        using var reader = new StreamReader(request.Body);

        Assert.Equal("""{"id":1}""", reader.ReadToEnd());
    }

    [VerifyTest]
    public void ReadsAPlainBodyAsItStands()
    {
        var request = _adapter.CreateRequest(
            Event(body: """{"id":1}"""),
            TestLambdaContext.Instance
        );

        using var reader = new StreamReader(request.Body);

        Assert.Equal("""{"id":1}""", reader.ReadToEnd());
    }

    [VerifyTest]
    public void AnAbsentBodyIsEmptyRatherThanNull()
    {
        var request = _adapter.CreateRequest(Event(), TestLambdaContext.Instance);

        Assert.NotNull(request.Body);
        Assert.Equal(0, request.Body.Length);
    }

    // ------------------------------------------------------------------ payload format 1.0

    [VerifyTest]
    public void AGatewayEventReadsItsMethodPathAndHeaders()
    {
        var request = _adapter.CreateRequest(
            Payloads.Payload(Payloads.RestJson),
            TestLambdaContext.Instance
        );

        Assert.IsType<LambdaProxyRequest>(request);
        Assert.Equal("GET", request.Method);
        Assert.Equal("/orders/42", request.Path);
        Assert.Equal("application/json", request.Accept);
    }

    /// <summary>
    /// API Gateway decodes the query string for 1.0 as it does for 2.0, so a "+" in a timestamp
    /// arrives as itself.
    /// </summary>
    [VerifyTest]
    public void AGatewayEventsQueryStringIsNotDecodedTwice()
    {
        var request = _adapter.CreateRequest(
            Payloads.Payload(Payloads.RestJson),
            TestLambdaContext.Instance
        );

        Assert.Equal("2026-01-01T00:00:00+01:00", request.QueryString.Get("at").ToString());
    }

    [VerifyTest]
    public void AGatewayEventsCookiesComeFromTheCookieHeader()
    {
        var request = _adapter.CreateRequest(
            Payloads.Payload(Payloads.RestJson),
            TestLambdaContext.Instance
        );

        Assert.Equal(["session=abc123", "theme=dark"], request.Cookies);
    }

    /// <summary>
    /// Splitting the header strips a space or a tab around each pair, and keeps a trailing U+00A0
    /// that belongs to the value.
    /// </summary>
    [VerifyTest]
    public void AGatewayEventsCookiePairsKeepOtherWhiteSpace()
    {
        var request = _adapter.CreateRequest(
            Payloads.Payload(
                """
                {"resource":"/","path":"/","httpMethod":"GET",
                 "headers":{"Cookie":"session=abc\u00A0;\ttheme=dark "},
                 "multiValueHeaders":{"Cookie":["session=abc\u00A0;\ttheme=dark "]},
                 "requestContext":{"stage":"prod","path":"/prod/"}}
                """
            ),
            TestLambdaContext.Instance
        );

        Assert.Equal(["session=abc\u00A0", "theme=dark"], request.Cookies);
    }

    [VerifyTest]
    public void AGatewayEventsCallerIsTheSourceIp()
    {
        var request = _adapter.CreateRequest(
            Payloads.Payload(Payloads.RestJson),
            TestLambdaContext.Instance
        );

        Assert.Equal("203.0.113.7", request.Transport.Get(KnownTransportKeys.ClientAddress));
        Assert.Equal("api.example.test", request.Transport.Get(KnownTransportKeys.ServerAddress));
        Assert.Equal("1.1", request.Transport.Get(KnownTransportKeys.NetworkProtocolVersion));
    }

    /// <summary>
    /// A REST API's path excludes the stage, so a resource named like the stage is left alone.
    /// </summary>
    [VerifyTest]
    public void ARestApiPathKeepsASegmentNamedLikeTheStage()
    {
        var request = _adapter.CreateRequest(
            Payloads.Payload(
                """
                {"httpMethod":"GET","path":"/prod/reports",
                 "requestContext":{"stage":"prod","path":"/prod/prod/reports"}}
                """
            ),
            TestLambdaContext.Instance
        );

        Assert.Equal("/prod/reports", request.Path);
    }

    /// <summary>
    /// An HTTP API integration set to 1.0 states the version, and on the API's own host its path
    /// starts with the stage.
    /// </summary>
    [VerifyTest]
    public void AnHttpApiFormatOnePathLosesItsStage()
    {
        var request = _adapter.CreateRequest(
            Payloads.Payload(
                """
                {"version":"1.0","httpMethod":"GET","path":"/prod/orders/42",
                 "requestContext":{"domainName":"abcdefgh.execute-api.us-east-1.amazonaws.com",
                   "stage":"prod","path":"/prod/orders/42"}}
                """
            ),
            TestLambdaContext.Instance
        );

        Assert.Equal("/orders/42", request.Path);
    }

    /// <summary>
    /// A custom domain's mapping sends the path without the stage, so a first segment named like
    /// the stage is the client's.
    /// </summary>
    [VerifyTest]
    public void AnHttpApiFormatOnePathBehindACustomDomainRoutesAsSent()
    {
        var request = _adapter.CreateRequest(
            Payloads.Payload(
                """
                {"version":"1.0","httpMethod":"GET","path":"/orders/nope",
                 "requestContext":{"domainName":"api.example.com","stage":"orders",
                   "path":"/orders/nope"}}
                """
            ),
            TestLambdaContext.Instance
        );

        Assert.Equal("/orders/nope", request.Path);
    }

    /// <summary>
    /// A load balancer passes the query string on encoded, so it is decoded here, once.
    /// </summary>
    [VerifyTest]
    public void ALoadBalancersQueryStringIsDecoded()
    {
        var request = _adapter.CreateRequest(
            Payloads.Payload(Payloads.AlbJson),
            TestLambdaContext.Instance
        );

        Assert.Equal("2026-01-01T00:00:00+01:00", request.QueryString.Get("at").ToString());
    }

    /// <summary>
    /// The last X-Forwarded-For entry is the one the load balancer appended. The first is whatever
    /// the caller sent.
    /// </summary>
    [VerifyTest]
    public void ALoadBalancersCallerIsTheAddressItAppended()
    {
        var request = _adapter.CreateRequest(
            Payloads.Payload(Payloads.AlbJson),
            TestLambdaContext.Instance
        );

        Assert.Equal("203.0.113.9", request.Transport.Get(KnownTransportKeys.ClientAddress));
        Assert.Equal(
            "orders.example.test",
            request.Transport.Get(KnownTransportKeys.ServerAddress)
        );
        Assert.Equal("http", request.Transport.Get(KnownTransportKeys.UrlScheme));
    }

    [VerifyTest]
    public void ABase64FormatOneBodyIsDecoded()
    {
        var request = _adapter.CreateRequest(
            Payloads.Payload(
                """
                {"httpMethod":"POST","path":"/orders","requestContext":{"stage":"prod"},
                 "body":"eyJpZCI6MX0=","isBase64Encoded":true}
                """
            ),
            TestLambdaContext.Instance
        );

        using var reader = new StreamReader(request.Body);

        Assert.Equal("""{"id":1}""", reader.ReadToEnd());
    }

    [VerifyTest]
    public void AnEventFromNoFrontDoorSaysWhichItServes()
    {
        var failure = Assert.Throws<InvalidOperationException>(() =>
            _adapter.CreateRequest(
                Payloads.Payload("""{"orderId":"abc"}"""),
                TestLambdaContext.Instance
            )
        );

        Assert.Contains("REST API", failure.Message);
        Assert.Contains("Application Load", failure.Message);
    }

    // ------------------------------------------------------------------ the stage prefix

    private const string ExecuteApi = "abcdefgh.execute-api.us-east-1.amazonaws.com";

    /// <summary>
    /// The stage is removed only as a whole segment. The stage "todo" once routed "/todos/1" as
    /// "s/1".
    /// </summary>
    [VerifyTest]
    [Row("/todo/todos/1", "todo", "/todos/1")]
    [Row("/todos/1", "todo", "/todos/1")]
    [Row("/todo", "todo", "/")]
    [Row("/orders", "$default", "/orders")]
    [Row("/orders", null, "/orders")]
    public void TheStageIsRemovedOnlyAsAWholeSegment(string path, string? stage, string expected)
    {
        Assert.Equal(expected, LambdaHttpRequest.StripStagePath(path, stage, ExecuteApi));
    }

    /// <summary>
    /// Only the API's own host puts the stage in front of the path. A custom domain's mapping
    /// sends it without, and a function URL has none.
    /// </summary>
    [VerifyTest]
    [Row("api.example.com")]
    [Row("abcdefgh.lambda-url.us-east-1.on.aws")]
    [Row("")]
    [Row(null)]
    public void TheStageIsLeftOnAPathFromAnyOtherHost(string? domainName)
    {
        Assert.Equal(
            "/orders/nope",
            LambdaHttpRequest.StripStagePath("/orders/nope", "orders", domainName)
        );
    }

    /// <summary>
    /// A route whose first segment is the stage's name, through a custom domain and through the
    /// API's own host.
    /// </summary>
    [VerifyTest]
    [Row("api.example.com", "/orders/nope")]
    [Row(ExecuteApi, "/nope")]
    public void ARouteNamedLikeTheStageIsStrippedOnlyOnTheExecuteApiHost(
        string domainName,
        string expected
    )
    {
        Assert.Equal(expected, PathOf(FormatTwo(domainName, "/orders/nope", "orders")));
    }

    [VerifyTest]
    [Row(ExecuteApi, true)]
    [Row("ABCDEFGH.EXECUTE-API.EU-WEST-1.AMAZONAWS.COM", true)]
    [Row("abcdefgh.execute-api.cn-north-1.amazonaws.com.cn", true)]
    [Row("execute-api.us-east-1.amazonaws.com", false)]
    [Row(".execute-api.us-east-1.amazonaws.com", false)]
    [Row("a.b.execute-api.us-east-1.amazonaws.com", false)]
    [Row("abcdefgh.execute-api..amazonaws.com", false)]
    [Row("abcdefgh.execute-api.amazonaws.com", false)]
    [Row("abcdefgh.execute-api.us-east-1.amazonaws.com.example.com", false)]
    [Row("abcdefgh.lambda-url.us-east-1.on.aws", false)]
    [Row("api.example.com", false)]
    [Row("", false)]
    [Row(null, false)]
    public void AnApisOwnHostIsToldByItsName(string? domainName, bool expected)
    {
        Assert.Equal(expected, LambdaHttpRequest.IsExecuteApiHost(domainName));
    }

    // ------------------------------------------------------------------ the encoded path

    private string PathOf(string json) =>
        _adapter.CreateRequest(Payloads.Payload(json), TestLambdaContext.Instance).Path;

    private static string FormatTwo(string domainName, string rawPath, string stage = "$default") =>
        $$$"""
            {"version":"2.0","rawPath":"{{{rawPath}}}",
             "requestContext":{"domainName":"{{{domainName}}}","stage":"{{{stage}}}",
               "http":{"method":"GET","path":"{{{rawPath}}}"}}
            }
            """;

    [VerifyTest]
    [Row("/notices/caf%C3%A9", "/notices/café")]
    [Row("/notices/a%20b", "/notices/a b")]
    [Row("/notices/a%2Fb", "/notices/a%2Fb")]
    public void AFunctionUrlsPathIsDecoded(string rawPath, string expected)
    {
        Assert.Equal(expected, PathOf(FormatTwo("abcdefgh.lambda-url.us-east-1.on.aws", rawPath)));
    }

    /// <summary>
    /// What API Gateway delivered reaches the router unchanged. The <c>%41</c> is what a client's
    /// <c>%2541</c> arrives as, and a second decode would make it <c>A</c>.
    /// </summary>
    [VerifyTest]
    [Row("abcdefgh.execute-api.us-east-1.amazonaws.com")]
    [Row("api.example.com")]
    public void AnHttpApisPathIsLeftAsItArrived(string domainName)
    {
        Assert.Equal("/notices/%41", PathOf(FormatTwo(domainName, "/notices/%41")));
        Assert.Equal("/notices/a b", PathOf(FormatTwo(domainName, "/notices/a b")));
    }

    /// <summary>
    /// The stage comes off the form API Gateway delivered, with nothing decoded.
    /// </summary>
    [VerifyTest]
    public void AnHttpApisStageIsRemovedFromThePathAsItArrived()
    {
        Assert.Equal("/notices/%41", PathOf(FormatTwo(ExecuteApi, "/prod/notices/%41", "prod")));
    }

    [VerifyTest]
    [Row("/notices/caf%C3%A9", "/notices/café")]
    [Row("/notices/a%20b", "/notices/a b")]
    public void ARestApisPathIsDecoded(string path, string expected)
    {
        Assert.Equal(
            expected,
            PathOf(
                $$$"""
                {"httpMethod":"GET","path":"{{{path}}}","requestContext":{"stage":"prod"}}
                """
            )
        );
    }

    [VerifyTest]
    [Row("/notices/caf%C3%A9", "/notices/café")]
    [Row("/notices/a%20b", "/notices/a b")]
    public void ALoadBalancersPathIsDecoded(string path, string expected)
    {
        Assert.Equal(
            expected,
            PathOf(
                $$$"""
                {"requestContext":{"elb":{"targetGroupArn":"arn:aws:elasticloadbalancing:us-east-1:123:targetgroup/n/abc"}},
                 "httpMethod":"GET","path":"{{{path}}}","headers":{}}
                """
            )
        );
    }

    /// <summary>
    /// Unmeasured, and treated as encoded because AWS's Lambda Test Tool sends it encoded. The
    /// stage comes off first.
    /// </summary>
    [VerifyTest]
    public void AnHttpApiFormatOnePathIsDecodedAfterItsStageIsRemoved()
    {
        Assert.Equal(
            "/notices/café",
            PathOf(
                """
                {"version":"1.0","httpMethod":"GET","path":"/prod/notices/caf%C3%A9",
                 "requestContext":{"domainName":"abcdefgh.execute-api.us-east-1.amazonaws.com",
                   "stage":"prod"}}
                """
            )
        );
    }

    // ------------------------------------------------------------------ the headers

    /// <summary>
    /// A payload format 2.0 header reaches the binder whole, as Kestrel delivers it. Split at its
    /// comma, an HTTP-date bound as <c>Tue,01 Sep 2026 12:00:00 GMT</c> and never matched.
    /// </summary>
    [VerifyTest]
    public void AFormatTwoHeaderValueKeepsItsCommas()
    {
        var request = _adapter.CreateRequest(
            Payloads.Payload(
                """
                {"version":"2.0","rawPath":"/orders",
                 "headers":{"if-modified-since":"Tue, 01 Sep 2026 12:00:00 GMT","x-tag":"red, green"},
                 "requestContext":{"domainName":"abcdefgh.execute-api.us-east-1.amazonaws.com",
                   "stage":"$default","http":{"method":"GET","path":"/orders"}}}
                """
            ),
            TestLambdaContext.Instance
        );

        var date = request.Headers["If-Modified-Since"];

        Assert.Single(date);
        Assert.Equal("Tue, 01 Sep 2026 12:00:00 GMT", date.ToString());
        Assert.Equal(["red, green"], request.Headers["X-Tag"].ToArray());
    }

    [VerifyTest]
    [Row("abcdefgh.lambda-url.us-east-1.on.aws", true)]
    [Row("ABCDEFGH.LAMBDA-URL.EU-WEST-1.ON.AWS", true)]
    [Row("abcdefgh.execute-api.us-east-1.amazonaws.com", false)]
    [Row("lambda-url.us-east-1.on.aws", false)]
    [Row(".lambda-url.us-east-1.on.aws", false)]
    [Row("abcdefgh.lambda-url..on.aws", false)]
    [Row("abcdefgh.lambda-url.on.aws", false)]
    [Row("abcdefgh.lambda-url.us-east-1.on.aws.example.com", false)]
    [Row("on.aws", false)]
    [Row("", false)]
    [Row(null, false)]
    public void AFunctionUrlIsToldByItsHost(string? domainName, bool expected)
    {
        Assert.Equal(expected, LambdaHttpRequest.IsFunctionUrl(domainName));
    }

    // ------------------------------------------------------------------ the response

    [VerifyTest]
    public async Task AnUnsetStatusBecomesTwoHundred()
    {
        Assert.Equal(200, (await Answer(_ => { })).StatusCode);
    }

    /// <summary>
    /// The 404 this transport could not send. The status was backed by a non-nullable int, so the
    /// not-found handler never found it unset, and every unmatched path came back as an empty 200 -
    /// while the streaming transport returned 404 for the same application.
    /// </summary>
    [VerifyTest]
    public async Task AStatusTheHandlerSetSurvives()
    {
        Assert.Equal(404, (await Answer(r => r.Status = 404)).StatusCode);
    }

    [VerifyTest]
    public async Task HeadersReachTheGateway()
    {
        var proxy = await Answer(r => r.Headers.Set("X-Trace", "abc"));

        Assert.Equal("abc", proxy.Headers["X-Trace"]);
    }

    [VerifyTest]
    public async Task CookiesGoInTheirOwnArrayRatherThanAHeader()
    {
        var proxy = await Answer(r => r.Cookies.Append("session", "abc123"));

        Assert.Contains(proxy.Cookies, c => c.StartsWith("session=abc123"));
        Assert.DoesNotContain(
            proxy.Headers,
            h => h.Key.Equals("Set-Cookie", StringComparison.OrdinalIgnoreCase)
        );
    }

    [VerifyTest]
    public async Task NoCookiesMeansAnEmptyArray()
    {
        Assert.Empty((await Answer(_ => { })).Cookies);
    }

    [VerifyTest]
    public async Task ABinaryBodyIsBase64Encoded()
    {
        var proxy = await Answer(r =>
        {
            r.IsBinary = true;
            r.Body.Write("hardened"u8);
        });

        Assert.True(proxy.IsBase64Encoded);
        Assert.Equal("hardened", Encoding.UTF8.GetString(Convert.FromBase64String(proxy.Body)));
    }

    /// <summary>
    /// A non-binary body that is not valid UTF-8 gets the replacement character, not a throw.
    /// </summary>
    /// <remarks>
    /// Worth pinning because the response used to go out through
    /// <c>APIGatewayHttpApiV2ProxyResponse.Body</c>, a string, so the substitution was
    /// <c>Encoding.UTF8.GetString</c>'s. Writing the bytes straight into the payload hands that
    /// decision to the JSON writer's encoder instead, and this asserts the two agree - a handler
    /// that writes a stray byte without setting IsBinary still answers rather than failing the
    /// invocation.
    /// </remarks>
    [VerifyTest]
    public async Task InvalidUtf8InATextBodyIsReplacedRatherThanThrown()
    {
        var proxy = await Answer(r => r.Body.Write([0x41, 0xFF, 0x42]));

        Assert.Equal("A\uFFFDB", proxy.Body);
    }

    [VerifyTest]
    public async Task ATextBodyIsNotEncoded()
    {
        var proxy = await Answer(r => r.Body.Write("""{"ok":true}"""u8));

        Assert.False(proxy.IsBase64Encoded);
        Assert.Equal("""{"ok":true}""", proxy.Body);
    }

    // ------------------------------------------------------------------ the 1.0 response

    /// <summary>
    /// Payload format 1.0 has no cookies array, so each Set-Cookie is its own value in
    /// multiValueHeaders.
    /// </summary>
    [VerifyTest]
    public async Task AGatewayAnswerCarriesEachCookieAsItsOwnHeaderValue()
    {
        var answer = await AnswerFormatOne(
            Payloads.RestJson,
            r =>
            {
                r.Status = 201;
                r.Headers.Set("X-Trace", "abc");
                r.Cookies.Append("session", "abc123");
                r.Cookies.Append("theme", "dark");
            }
        );

        Assert.Equal(201, answer.GetProperty("statusCode").GetInt32());
        Assert.False(answer.TryGetProperty("cookies", out _));
        Assert.False(answer.TryGetProperty("statusDescription", out _));

        var headers = answer.GetProperty("multiValueHeaders");

        Assert.Equal("abc", headers.GetProperty("X-Trace")[0].GetString());
        Assert.Equal(2, headers.GetProperty("Set-Cookie").GetArrayLength());
        Assert.StartsWith("session=abc123", headers.GetProperty("Set-Cookie")[0].GetString());
    }

    /// <summary>
    /// A load balancer needs a statusDescription, and reads single-valued headers when the event
    /// came with them.
    /// </summary>
    [VerifyTest]
    public async Task ALoadBalancerAnswerHasAStatusDescriptionAndSingleValuedHeaders()
    {
        var answer = await AnswerFormatOne(
            Payloads.AlbJson,
            r =>
            {
                r.Status = 404;
                r.Headers.Set("X-Trace", "abc");
                r.Cookies.Append("session", "abc123");
            }
        );

        Assert.Equal("404 Not Found", answer.GetProperty("statusDescription").GetString());
        Assert.False(answer.TryGetProperty("multiValueHeaders", out _));
        Assert.Equal("abc", answer.GetProperty("headers").GetProperty("X-Trace").GetString());
        Assert.StartsWith(
            "session=abc123",
            answer.GetProperty("headers").GetProperty("Set-Cookie").GetString()
        );
    }

    [VerifyTest]
    public async Task ALoadBalancerWithMultiValueHeadersIsAnsweredWithThem()
    {
        var answer = await AnswerFormatOne(
            """
            {"requestContext":{"elb":{"targetGroupArn":"arn"}},"httpMethod":"GET","path":"/orders",
             "multiValueHeaders":{"accept":["application/json"]},"body":"","isBase64Encoded":false}
            """,
            r => r.Status = 200
        );

        Assert.Equal("200 OK", answer.GetProperty("statusDescription").GetString());
        Assert.True(answer.TryGetProperty("multiValueHeaders", out _));
        Assert.False(answer.TryGetProperty("headers", out _));
    }

    // ------------------------------------------------------------------ helpers

    private async Task<JsonElement> AnswerFormatOne(string json, Action<LambdaHttpResponse> write)
    {
        var request = _adapter.CreateRequest(Payloads.Payload(json), TestLambdaContext.Instance);
        var response = (LambdaHttpResponse)_adapter.CreateResponse(new MemoryStream());

        write(response);

        var output = new MemoryStream();

        await _adapter.WriteResponse(new ResponseOnlyContext(response, request), output);

        return JsonDocument.Parse(output.ToArray()).RootElement;
    }

    private static LambdaPayload Event(string? body = null, bool base64 = false)
    {
        var proxy = new APIGatewayHttpApiV2ProxyRequest
        {
            RawPath = "/orders",
            Version = "2.0",
            Body = body,
            IsBase64Encoded = base64,
            RequestContext = new APIGatewayHttpApiV2ProxyRequest.ProxyRequestContext
            {
                Http = new APIGatewayHttpApiV2ProxyRequest.HttpDescription
                {
                    Method = "POST",
                    Path = "/orders",
                },
            },
        };

        return new LambdaPayload(
            JsonSerializer.SerializeToUtf8Bytes(
                proxy,
                TestSerializerContext.Default.APIGatewayHttpApiV2ProxyRequest
            )
        );
    }

    /// <summary>Runs the response half: build one, let the caller write to it, read the payload.</summary>
    private async Task<APIGatewayHttpApiV2ProxyResponse> Answer(Action<LambdaHttpResponse> write)
    {
        var response = (LambdaHttpResponse)_adapter.CreateResponse(new MemoryStream());

        write(response);

        var output = new MemoryStream();

        // The request says which front door is waiting, and so which format to answer in.
        var request = _adapter.CreateRequest(Event(), TestLambdaContext.Instance);

        await _adapter.WriteResponse(new ResponseOnlyContext(response, request), output);

        output.Position = 0;

        return JsonSerializer.Deserialize(
            output,
            TestSerializerContext.Default.APIGatewayHttpApiV2ProxyResponse
        )!;
    }
}
