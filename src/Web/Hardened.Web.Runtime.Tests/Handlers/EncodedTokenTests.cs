using Hardened.Requests.Abstract.Errors;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Logging;
using Hardened.Requests.Abstract.PathTokens;
using Hardened.Requests.Runtime.Execution;
using Hardened.Requests.Runtime.Paths;
using Hardened.Requests.Runtime.QueryString;
using Hardened.Requests.Testing;
using Hardened.Web.Runtime.Configuration;
using Hardened.Web.Runtime.Handlers;
using Hardened.Web.Runtime.Responses;
using Hardened.Web.Runtime.Routing;
using Microsoft.Extensions.Options;
using NSubstitute;
using Xunit;

namespace Hardened.Web.Runtime.Tests.Handlers;

/// <summary>
/// A token's value is the client's text for it, percent-decoded once.
/// </summary>
/// <remarks>
/// <para>
/// Each request is built the way a host builds one: <c>Path</c> decoded by Kestrel's rule, which
/// leaves <c>%2F</c>, and the request target as sent on the transport. The routes are a real
/// <see cref="RuntimeRouteTable"/>, so the second match runs the same matcher the first did.
/// </para>
/// </remarks>
public class EncodedTokenTests
{
    [Theory]
    [InlineData("/notices/a%2Fb/dismiss", "a/b")]
    [InlineData("/notices/a%2fb/dismiss", "a/b")]
    [InlineData("/notices/a%252Fb/dismiss", "a%2Fb")]
    [InlineData("/notices/a%25b/dismiss", "a%b")]
    [InlineData("/notices/a%2525b/dismiss", "a%25b")]
    [InlineData("/notices/a%zz/dismiss", "a%zz")]
    [InlineData("/notices/a%2Fb%zz/dismiss", "a/b%zz")]
    [InlineData("/notices/a%2Fb%2/dismiss", "a/b%2")]
    [InlineData("/notices/%FF%2F/dismiss", "%FF/")]
    [InlineData("/notices/caf%C3%A9%2F/dismiss", "café/")]
    [InlineData("/notices/a%20b/dismiss", "a b")]
    public async Task ATokenIsTheClientsTextDecodedOnce(string sent, string expected)
    {
        var fixture = new Fixture();

        await fixture.Send(sent);

        Assert.Equal("GET /notices/{id}/dismiss", fixture.Handled);
        Assert.Equal(expected, fixture.Token("id"));
    }

    [Fact]
    public async Task EachTokenInARouteIsReadOnItsOwn()
    {
        var fixture = new Fixture();

        await fixture.Send("/pair/a%2Fb/c%252Fd");

        Assert.Equal("a/b", fixture.Token("first"));
        Assert.Equal("c%2Fd", fixture.Token("second"));
    }

    [Fact]
    public async Task ATokenWithNoEscapeBesideOneThatHasIsLeftAsItWas()
    {
        var fixture = new Fixture();

        await fixture.Send("/pair/plain/c%2Fd");

        Assert.Equal("plain", fixture.Token("first"));
        Assert.Equal("c/d", fixture.Token("second"));
    }

    /// <summary>
    /// A catch-all keeps the value it binds today. The generated link writes one unescaped and
    /// static content reads the path by Kestrel's rule, so <c>%2F</c> stays as sent.
    /// </summary>
    [Theory]
    [InlineData("/files/a%2Fb/c", "a%2Fb/c")]
    [InlineData("/files/a%252Fb", "a%2Fb")]
    [InlineData("/files/a%25b", "a%b")]
    public async Task ACatchAllKeepsTheValueItBindsToday(string sent, string expected)
    {
        var fixture = new Fixture();

        await fixture.Send(sent);

        Assert.Equal("GET /files/{*path}", fixture.Handled);
        Assert.Equal(expected, fixture.Token("path"));
    }

    /// <summary>
    /// A token before a catch-all is read from the target even though the catch-all is not.
    /// </summary>
    [Fact]
    public async Task ATokenBeforeACatchAllIsStillRead()
    {
        var fixture = new Fixture();

        await fixture.Send("/tenants/a%2Fb/files/c%2Fd");

        Assert.Equal("a/b", fixture.Token("tenant"));
        Assert.Equal("c%2Fd", fixture.Token("path"));
    }

    [Theory]
    [InlineData("/notices/a%2Fb/dismiss/", "a/b")]
    [InlineData("/notices/a%252Fb/dismiss/", "a%2Fb")]
    public async Task ARouteReachedByTheTrailingSlashAlternativeIsReadToo(
        string sent,
        string expected
    )
    {
        var fixture = new Fixture(TrailingSlash.Normalise);

        await fixture.Send(sent);

        Assert.Equal("GET /notices/{id}/dismiss", fixture.Handled);
        Assert.Equal(expected, fixture.Token("id"));
    }

    [Fact]
    public async Task ATransportThatKeepsNoTargetKeepsTodaysValue()
    {
        var fixture = new Fixture();

        await fixture.Send("/notices/a%2Fb/dismiss", EmptyTransportInfo.Instance);

        Assert.Equal("a%2Fb", fixture.Token("id"));
    }

    /// <summary>
    /// A target that does not decode to the path that was matched describes another request: a
    /// server-wide <c>OPTIONS</c>, an absolute URL, dot segments the server removed, a path base,
    /// or a path a middleware rewrote. The value stays as the path gave it.
    /// </summary>
    [Theory]
    [InlineData("*")]
    [InlineData("http://example.test/notices/a%2Fb/dismiss")]
    [InlineData("/x/../notices/a%2Fb/dismiss")]
    [InlineData("/notices/./a%2Fb/dismiss")]
    [InlineData("/base/notices/a%2Fb/dismiss")]
    [InlineData("/legacy/a%2Fb/dismiss")]
    [InlineData("")]
    public async Task ATargetThatIsNotThePathKeepsTodaysValue(string target)
    {
        var fixture = new Fixture();

        await fixture.Send(
            "/notices/a%2Fb/dismiss",
            new TestTransportInfo((KnownTransportKeys.RequestTargetPath, target))
        );

        Assert.Equal("GET /notices/{id}/dismiss", fixture.Handled);
        Assert.Equal("a%2Fb", fixture.Token("id"));
    }

    /// <summary>
    /// A constraint sees the value before the final decode, so the second match can disagree with
    /// the first. The route was chosen by the path, and its value stays as the path gave it.
    /// </summary>
    [Fact]
    public async Task ASecondMatchThatFindsNoRouteKeepsTodaysValue()
    {
        var fixture = new Fixture();

        // The path gives a%2Fb, five characters; the target gives a%252Fb, seven.
        await fixture.Send("/short/a%252Fb");

        Assert.Equal("GET /short/{code:maxlength(5)}", fixture.Handled);
        Assert.Equal("a%2Fb", fixture.Token("code"));
    }

    [Fact]
    public async Task ASecondMatchThatFindsAnotherRouteKeepsTodaysValue()
    {
        var fixture = new Fixture();

        // The path gives a%2Fb, which passes maxlength(5). The target gives a%252Fb, which fails it
        // and reaches the unconstrained route instead.
        await fixture.Send("/either/a%252Fb");

        Assert.Equal("GET /either/{code:maxlength(5)}", fixture.Handled);
        Assert.Equal("a%2Fb", fixture.Token("code"));
    }

    /// <summary>
    /// A request whose values hold no percent sign never asks the transport, and dispatches the
    /// collection the match bound.
    /// </summary>
    [Theory]
    [InlineData("/notices/plain/dismiss")]
    [InlineData("/notices/caf%C3%A9/dismiss")]
    [InlineData("/notices/a%20b/dismiss")]
    [InlineData("/static%25/dismiss")]
    public async Task AValueWithNoPercentSignNeverAsksTheTransport(string sent)
    {
        var fixture = new Fixture();
        var transport = Substitute.For<ITransportInfo>();

        await fixture.Send(sent, transport);

        Assert.NotNull(fixture.Handled);
        transport.DidNotReceiveWithAnyArgs().Get(default!);
    }

    [Fact]
    public async Task ARouteWithNoTokensNeverAsksTheTransport()
    {
        var fixture = new Fixture();
        var transport = Substitute.For<ITransportInfo>();

        await fixture.Send("/plain%2Fpath", transport);

        transport.DidNotReceiveWithAnyArgs().Get(default!);
    }

    private sealed class Fixture
    {
        private readonly WebExecutionHandlerService _service;
        private IExecutionContext? _context;

        public Fixture(TrailingSlash trailingSlash = TrailingSlash.Strict)
        {
            var builder = new RuntimeRouteTableBuilder();

            foreach (
                var template in new[]
                {
                    "/notices/{id}/dismiss",
                    "/pair/{first}/{second}",
                    "/files/{*path}",
                    "/tenants/{tenant}/files/{*path}",
                    "/short/{code:maxlength(5)}",
                    "/either/{code:maxlength(5)}",
                    "/either/{text}",
                    "/static%/dismiss",
                    "/plain%2Fpath",
                }
            )
            {
                Assert.True(
                    builder.TryAdd(template, "GET", path => new Handler(this, path), out var error),
                    error
                );
            }

            _service = new WebExecutionHandlerService(
                [new TableProvider(builder.Build())],
                [],
                Substitute.For<IResourceNotFoundHandler>(),
                Substitute.For<IMethodNotAllowedHandler>(),
                Substitute.For<IRequestLogger>(),
                Options.Create<IWebRoutingConfiguration>(
                    new WebRoutingConfiguration { TrailingSlash = trailingSlash }
                )
            );
        }

        /// <summary>The template of the handler that ran, or null.</summary>
        public string? Handled { get; private set; }

        /// <summary>Sends <paramref name="target"/> as a host does, with the target on the transport.</summary>
        public Task Send(string target, ITransportInfo? transport = null)
        {
            var request = new TestExecutionRequest(
                "GET",
                PathDecoder.Decode(target),
                null,
                QueryStringParser.ParseFromPath(target)
            )
            {
                Transport =
                    transport
                    ?? new TestTransportInfo((KnownTransportKeys.RequestTargetPath, target)),
            };

            _context = new TestExecutionContext(
                Substitute.For<IServiceProvider>(),
                Substitute.For<IServiceProvider>(),
                Substitute.For<IKnownServices>(),
                request,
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
                        _owner.Handled = "GET " + HandlerInfo.Path;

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
