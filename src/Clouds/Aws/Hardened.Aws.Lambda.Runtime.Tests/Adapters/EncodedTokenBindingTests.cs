using Hardened.Aws.Lambda.Http;
using Hardened.Aws.Lambda.Runtime.Tests.Infrastructure;
using Hardened.Requests.Abstract.Errors;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Logging;
using Hardened.Requests.Abstract.PathTokens;
using Hardened.Requests.Runtime.Execution;
using Hardened.Requests.Testing;
using Hardened.Web.Runtime.Configuration;
using Hardened.Web.Runtime.Handlers;
using Hardened.Web.Runtime.Responses;
using Hardened.Web.Runtime.Routing;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Hardened.Aws.Lambda.Runtime.Tests.Adapters;

/// <summary>
/// A token's value on each front door, from the event through the adapter to the route.
/// </summary>
/// <remarks>
/// <para>
/// Each request is the one <see cref="LambdaHttpAdapter"/> builds from the event, so its
/// <c>Path</c> and its transport are what a deployed function gets. The routes are a real
/// <see cref="RuntimeRouteTable"/> behind <see cref="WebExecutionHandlerService"/>, which is what
/// reads the client's path off the transport.
/// </para>
/// <para>
/// An HTTP API on payload format 2.0 is the exception. API Gateway decodes <c>rawPath</c> before
/// the function runs, so the event holds what API Gateway made of the client's path and not the
/// path itself. Each test of that front door sends what it delivers.
/// </para>
/// </remarks>
public class EncodedTokenBindingTests
{
    private const string Route = "/notices/{id}/dismiss";

    public static TheoryData<string, string?, string, string> SentByTheClient()
    {
        var data = new TheoryData<string, string?, string, string>();

        (string Sent, string Bound)[] tokens =
        [
            ("a%2Fb", "a/b"),
            ("a%2fb", "a/b"),
            ("a%252Fb", "a%2Fb"),
            ("a%25b", "a%b"),
            ("caf%C3%A9", "café"),
        ];

        (string FrontDoor, string? Stage)[] frontDoors =
        [
            ("function URL", null),
            ("function URL", "prod"),
            ("REST API", null),
            ("REST API", "prod"),
            ("load balancer", null),
            ("HTTP API 1.0", null),
            ("HTTP API 1.0", "prod"),
        ];

        foreach (var (frontDoor, stage) in frontDoors)
        {
            foreach (var (sent, bound) in tokens)
            {
                data.Add(frontDoor, stage, sent, bound);
            }
        }

        return data;
    }

    /// <summary>
    /// The front doors whose event holds the path as the client sent it bind the client's text,
    /// decoded once, whatever stage is in front of it.
    /// </summary>
    [Theory]
    [MemberData(nameof(SentByTheClient))]
    public async Task ATokenIsTheClientsTextDecodedOnce(
        string frontDoor,
        string? stage,
        string sent,
        string expected
    )
    {
        var fixture = new Fixture();

        await fixture.Send(Event(frontDoor, stage, "/notices/" + sent + "/dismiss"));

        Assert.Equal(Route, fixture.Handled);
        Assert.Equal(expected, fixture.Token("id"));
    }

    /// <summary>
    /// The path routing re-reads is the event's, with the stage removed as <c>Path</c> has it
    /// removed. Were the stage left on, the target would not decode to <c>Path</c> and the token
    /// would keep <c>a%2Fb</c>.
    /// </summary>
    [Theory]
    [InlineData("function URL", null)]
    [InlineData("function URL", "prod")]
    [InlineData("REST API", "prod")]
    [InlineData("load balancer", null)]
    [InlineData("HTTP API 1.0", null)]
    [InlineData("HTTP API 1.0", "prod")]
    public void TheTransportAnswersTheEventsPathWithoutItsStage(string frontDoor, string? stage)
    {
        var request = Request(Event(frontDoor, stage, "/notices/a%252Fb/dismiss"));

        Assert.Equal(
            "/notices/a%252Fb/dismiss",
            request.Transport.Get(KnownTransportKeys.RequestTargetPath)
        );
        Assert.Equal("/notices/a%2Fb/dismiss", request.Path);
    }

    /// <summary>
    /// An HTTP API on payload format 2.0 binds what its <c>rawPath</c> holds, as it did before the
    /// other front doors answered the target.
    /// </summary>
    /// <remarks>
    /// <para>
    /// API Gateway decoded <c>rawPath</c> before the function ran. A <c>%2F</c> left in it is text
    /// API Gateway produced, and reading it as <c>/</c> would decode the client's path a second
    /// time. The transport answers null, so routing keeps the value <c>Path</c> gave.
    /// </para>
    /// <para>
    /// What API Gateway delivers is from third parties' captures, in hotsock/voker pull request 8.
    /// AWS does not document what <c>rawPath</c> holds.
    /// </para>
    /// </remarks>
    [Theory]
    [InlineData(null, "/notices/a%2Fb/dismiss", "a%2Fb")]
    [InlineData("prod", "/notices/a%2Fb/dismiss", "a%2Fb")]
    [InlineData(null, "/notices/a%b/dismiss", "a%b")]
    [InlineData(null, "/notices/café/dismiss", "café")]
    [InlineData("prod", "/notices/café/dismiss", "café")]
    public async Task AnHttpApisTokenIsWhatApiGatewayDelivered(
        string? stage,
        string delivered,
        string expected
    )
    {
        var fixture = new Fixture();

        await fixture.Send(Event("HTTP API 2.0", stage, delivered));

        Assert.Equal(Route, fixture.Handled);
        Assert.Equal(expected, fixture.Token("id"));
    }

    /// <summary>
    /// A client's <c>a%2Fb</c> reaches the function as <c>a/b</c>, two segments, so the route
    /// answers 404.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("prod")]
    public async Task AnEscapedSeparatorOnAnHttpApiIsTwoSegments(string? stage)
    {
        var fixture = new Fixture();

        await fixture.Send(Event("HTTP API 2.0", stage, "/notices/a/b/dismiss"));

        Assert.Null(fixture.Handled);
        Assert.True(fixture.NotFound);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("prod")]
    public void AnHttpApisTransportHasNoTarget(string? stage)
    {
        var request = Request(Event("HTTP API 2.0", stage, "/notices/a%2Fb/dismiss"));

        Assert.Null(request.Transport.Get(KnownTransportKeys.RequestTargetPath));
        Assert.Contains(KnownTransportKeys.RequestTargetPath, request.Transport.Keys);
    }

    /// <summary>
    /// The event each front door sends for a request to <paramref name="path"/>.
    /// </summary>
    /// <remarks>
    /// A REST API names the stage in <c>requestContext</c> and leaves it off <c>path</c>. The
    /// others carry a named stage in front of the path. A function URL is never deployed to one,
    /// and is sent one here because the adapter removes a stage from every payload format 2.0
    /// event.
    /// </remarks>
    private static string Event(string frontDoor, string? stage, string path)
    {
        var staged = stage == null ? path : "/" + stage + path;

        return frontDoor switch
        {
            "function URL" => FormatTwo("abcdefgh.lambda-url.us-east-1.on.aws", staged, stage),
            "HTTP API 2.0" => FormatTwo(
                "abcdefgh.execute-api.us-east-1.amazonaws.com",
                staged,
                stage
            ),
            "REST API" => $$$"""
                {"httpMethod":"GET","path":"{{{path}}}",
                 "requestContext":{"stage":"{{{stage ?? "prod"}}}","path":"{{{staged}}}"}}
                """,
            "load balancer" => $$$"""
                {"requestContext":{"elb":{"targetGroupArn":"arn:aws:elasticloadbalancing:us-east-1:123:targetgroup/n/abc"}},
                 "httpMethod":"GET","path":"{{{path}}}","headers":{}}
                """,
            "HTTP API 1.0" => $$$"""
                {"version":"1.0","httpMethod":"GET","path":"{{{staged}}}",
                 "requestContext":{"stage":"{{{stage ?? "$default"}}}"}}
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(frontDoor), frontDoor, null),
        };
    }

    private static string FormatTwo(string domainName, string rawPath, string? stage) =>
        $$$"""
            {"version":"2.0","rawPath":"{{{rawPath}}}",
             "requestContext":{"domainName":"{{{domainName}}}","stage":"{{{stage ?? "$default"}}}",
               "http":{"method":"GET","path":"{{{rawPath}}}"}}
            }
            """;

    private static IExecutionRequest Request(string json) =>
        new LambdaHttpAdapter().CreateRequest(Payloads.Payload(json), TestLambdaContext.Instance);

    private sealed class Fixture
    {
        private readonly WebExecutionHandlerService _service;
        private readonly IResourceNotFoundHandler _notFound =
            Substitute.For<IResourceNotFoundHandler>();
        private IExecutionContext? _context;

        public Fixture()
        {
            var builder = new RuntimeRouteTableBuilder();

            Assert.True(
                builder.TryAdd(Route, "GET", path => new Handler(this, path), out var error),
                error
            );

            _service = new WebExecutionHandlerService(
                [new TableProvider(builder.Build())],
                [],
                _notFound,
                Substitute.For<IMethodNotAllowedHandler>(),
                Substitute.For<IRequestLogger>(),
                Options.Create<IWebRoutingConfiguration>(new WebRoutingConfiguration())
            );
        }

        /// <summary>The template of the handler that ran, or null.</summary>
        public string? Handled { get; private set; }

        public bool NotFound => _notFound.ReceivedCalls().Any();

        public Task Send(string json)
        {
            _context = new TestExecutionContext(
                Substitute.For<IServiceProvider>(),
                Substitute.For<IServiceProvider>(),
                new StubKnownServices(),
                Request(json),
                new TestExecutionResponse(new MemoryStream()),
                TestContext.Current.CancellationToken
            );

            var chain = Substitute.For<IExecutionChain>();

            chain.Context.Returns(_context);

            return _service.Execute(chain);
        }

        public string Token(string name) => _context!.Request.PathTokens.Get(name).ToString();

        private sealed class Handler : IExecutionRequestHandler
        {
            private readonly Fixture _owner;

            public Handler(Fixture owner, string path)
            {
                _owner = owner;
                HandlerInfo = new ExecutionRequestHandlerInfo(
                    path,
                    "GET",
                    typeof(Handler),
                    "Handle"
                );
            }

            public IExecutionRequestHandlerInfo HandlerInfo { get; }

            public IExecutionChain GetExecutionChain(IExecutionContext context)
            {
                var chain = Substitute.For<IExecutionChain>();

                chain
                    .Next()
                    .Returns(_ =>
                    {
                        _owner.Handled = HandlerInfo.Path;

                        return Task.CompletedTask;
                    });

                return chain;
            }
        }
    }

    private sealed class TableProvider : IWebExecutionRequestHandlerProvider
    {
        private readonly RuntimeRouteTable _table;

        public TableProvider(RuntimeRouteTable table)
        {
            _table = table;
        }

        public RequestHandlerInfo? GetExecutionRequestHandler(
            IExecutionContext context,
            ref PathTokenCollection pathTokens
        ) => _table.Match(context.Request.Path, context.Request.Method, ref pathTokens);
    }
}
