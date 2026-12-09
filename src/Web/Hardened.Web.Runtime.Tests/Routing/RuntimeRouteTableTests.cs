using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Runtime.Execution;
using Hardened.Web.Runtime.Handlers;
using Hardened.Web.Runtime.Routing;
using Xunit;

namespace Hardened.Web.Runtime.Tests.Routing;

/// <summary>
/// The runtime matcher, driven directly.
/// </summary>
/// <remarks>
/// Every semantic here is one the generated table already has, and the point of the file is that
/// the two agree: a path that only exists at run time has to route the way the same path written as
/// an attribute would. Where a case is subtle the comment names the generated table's behaviour it
/// is reproducing.
/// </remarks>
public class RuntimeRouteTableTests
{
    [VerifyTest]
    public void LiteralPathMatches()
    {
        var table = Table(("/orders", "GET"));

        Assert.Equal("GET /orders", Named(table.Matched("/orders", "GET")));
        Assert.Null(table.Matched("/order", "GET"));
        Assert.Null(table.Matched("/orders/1", "GET"));
    }

    [VerifyTest]
    public void RootMatches()
    {
        var table = Table(("/", "GET"));

        Assert.Equal("GET /", Named(table.Matched("/", "GET")));
    }

    [VerifyTest]
    public void TokenBindsByName()
    {
        var table = Table(("/orders/{id}", "GET"));

        Assert.Equal("GET /orders/{id}", Named(table.Matched("/orders/42", "GET")));
        Assert.Equal("42", table.Tokens("/orders/42", "GET").Get("id").ToString());
    }

    [VerifyTest]
    public void SeveralTokensBindInOrder()
    {
        var table = Table(("/users/{userId}/posts/{postId}", "GET"));
        var tokens = table.Tokens("/users/7/posts/9", "GET");

        Assert.Equal("7", tokens.Get("userId").ToString());
        Assert.Equal("9", tokens.Get("postId").ToString());
    }

    /// <remarks>
    /// The whole reason a generated handler can be served at a path it was not compiled with: the
    /// binder reads the token called <c>id</c> rather than token 0.
    /// </remarks>
    [VerifyTest]
    public void TokenNamesComeFromTheRouteThatMatched()
    {
        var table = Table(("/a/{id}", "GET"), ("/b/{code}", "GET"));

        Assert.Equal("1", table.Tokens("/a/1", "GET").Get("id").ToString());
        Assert.Equal("", table.Tokens("/a/1", "GET").Get("code").ToString());
        Assert.Equal("2", table.Tokens("/b/2", "GET").Get("code").ToString());
    }

    [VerifyTest]
    public void LiteralBeatsToken()
    {
        var table = Table(("/orders/latest", "GET"), ("/orders/{id}", "GET"));

        Assert.Equal("GET /orders/latest", Named(table.Matched("/orders/latest", "GET")));
        Assert.Equal("GET /orders/{id}", Named(table.Matched("/orders/1", "GET")));
    }

    /// <remarks>
    /// A value that fails a constraint is not a match at all, so the walk is free to try the next
    /// alternative at the same position - which is what makes <c>{id:int}</c> a 404 rather than a
    /// 400.
    /// </remarks>
    [VerifyTest]
    public void ConstraintSelectsBetweenAlternatives()
    {
        var table = Table(("/items/{id:int}", "GET"), ("/items/{name:slug}", "GET"));

        Assert.Equal("GET /items/{id:int}", Named(table.Matched("/items/7", "GET")));
        Assert.Equal("GET /items/{name:slug}", Named(table.Matched("/items/blue-hat", "GET")));
        Assert.Null(table.Matched("/items/Not_A_Slug", "GET"));
    }

    [VerifyTest]
    public void ConstrainedTokenIsTriedBeforeAnUnconstrainedOne()
    {
        var table = Table(("/items/{anything}", "GET"), ("/items/{id:int}", "GET"));

        Assert.Equal("GET /items/{id:int}", Named(table.Matched("/items/7", "GET")));
        Assert.Equal("GET /items/{anything}", Named(table.Matched("/items/seven", "GET")));
    }

    [VerifyTest]
    public void ConstraintArgumentsAreRead()
    {
        var table = Table(("/pages/{page:int:min(1)}", "GET"));

        Assert.Equal("GET /pages/{page:int:min(1)}", Named(table.Matched("/pages/1", "GET")));
        Assert.Null(table.Matched("/pages/0", "GET"));
    }

    [VerifyTest]
    public void BacktracksPastAConstraintToAnotherBranch()
    {
        var table = Table(("/{id:int}/detail", "GET"), ("/{slug}/summary", "GET"));

        Assert.Equal("GET /{id:int}/detail", Named(table.Matched("/7/detail", "GET")));
        Assert.Equal("GET /{slug}/summary", Named(table.Matched("/7/summary", "GET")));
    }

    [VerifyTest]
    public void MethodNotAllowedCarriesTheVerbsThePathAnswers()
    {
        var table = Table(("/orders", "GET"), ("/orders", "POST"));
        var matched = table.Matched("/orders", "DELETE");

        Assert.NotNull(matched);
        Assert.Null(matched!.Handler);
        Assert.Equal("GET, POST, HEAD", matched.Allow);
    }

    /// <remarks>
    /// The routing table sends a HEAD to the GET handler and
    /// <c>WebExecutionHandlerService</c> drops the body on the way out, which is what makes the
    /// headers the same as the GET's.
    /// </remarks>
    [VerifyTest]
    public void HeadReachesGet()
    {
        var table = Table(("/orders", "GET"));

        Assert.Equal("GET /orders", Named(table.Matched("/orders", "HEAD")));
    }

    [VerifyTest]
    public void HeadReachesTheSameHandlerInstanceAsGet()
    {
        var table = Table(("/orders", "GET"));

        Assert.Same(
            table.Matched("/orders", "GET")!.Handler,
            table.Matched("/orders", "HEAD")!.Handler
        );
    }

    [VerifyTest]
    public void AnExplicitHeadWins()
    {
        var table = Table(("/orders", "GET"), ("/orders", "HEAD"));

        Assert.Equal("HEAD /orders", Named(table.Matched("/orders", "HEAD")));
    }

    [VerifyTest]
    public void MethodsAreComparedOrdinally()
    {
        var table = Table(("/orders", "GET"));

        Assert.Null(table.Matched("/orders", "get")!.Handler);
    }

    [VerifyTest]
    public void CatchAllTakesTheRestOfThePath()
    {
        var table = Table(("/assets/{*path}", "GET"));

        Assert.Equal("GET /assets/{*path}", Named(table.Matched("/assets/css/site.css", "GET")));
        Assert.Equal(
            "css/site.css",
            table.Tokens("/assets/css/site.css", "GET").Get("path").ToString()
        );
    }

    /// <remarks>
    /// A token names at least one character, catch-alls included: <c>{*name}</c> means the rest of
    /// the path, and <c>/assets/</c> has no rest. It used to bind the token to "" and answer 400
    /// about a URL that addresses no endpoint at all.
    /// </remarks>
    [VerifyTest]
    public void ATokenNamesAtLeastOneCharacter()
    {
        Assert.Null(Table(("/assets/{*path}", "GET")).Matched("/assets/", "GET"));
        Assert.Null(Table(("/orders/{id}", "GET")).Matched("/orders/", "GET"));
    }

    /// <remarks>
    /// The node for <c>orders</c> exists only to be passed through. Reaching it as the last segment
    /// is not a match, and the walk has to say so rather than answer from a node with no route on
    /// it.
    /// </remarks>
    [VerifyTest]
    public void ASegmentThatOnlyLeadsSomewhereIsNotAMatch()
    {
        var table = Table(("/orders/lines", "GET"));

        Assert.Null(table.Matched("/orders", "GET"));
    }

    [VerifyTest]
    public void ATokenDoesNotCrossASeparator()
    {
        Assert.Null(Table(("/orders/{id}", "GET")).Matched("/orders/1/lines", "GET"));
    }

    [VerifyTest]
    public void ALiteralRouteBeatsACatchAll()
    {
        var table = Table(("/assets/{*path}", "GET"), ("/assets/logo.svg", "GET"));

        Assert.Equal("GET /assets/logo.svg", Named(table.Matched("/assets/logo.svg", "GET")));
        Assert.Equal("GET /assets/{*path}", Named(table.Matched("/assets/other.svg", "GET")));
    }

    /// <remarks>
    /// <c>/orders</c> and <c>/orders/</c> are unrelated routes and always have been. Softening that
    /// is <c>TrailingSlash</c>, which <c>WebExecutionHandlerService</c> applies above every provider
    /// - so it applies to a registered route without this knowing about it.
    /// </remarks>
    [VerifyTest]
    public void ATrailingSlashIsADifferentPath()
    {
        var table = Table(("/orders", "GET"));

        Assert.Null(table.Matched("/orders/", "GET"));
    }

    [VerifyTest]
    public void CaseSensitiveByDefault()
    {
        var table = Table(("/Orders", "GET"));

        Assert.Null(table.Matched("/orders", "GET"));
        Assert.Equal("GET /Orders", Named(table.Matched("/Orders", "GET")));
    }

    [VerifyTest]
    public void CaseInsensitiveWhenTheEntryPointSaysSo()
    {
        var table = Table(true, ("/Orders/{id}", "GET"));

        Assert.Equal("GET /Orders/{id}", Named(table.Matched("/orders/7", "GET")));
        Assert.Equal("7", table.Tokens("/ORDERS/7", "GET").Get("id").ToString());
    }

    [VerifyTest]
    public void AnEmptyTableMatchesNothing()
    {
        Assert.Null(RuntimeRouteTable.Empty.Matched("/orders", "GET"));
    }

    [VerifyTest]
    public void APathThatIsNotAPathMatchesNothing()
    {
        var table = Table(("/orders", "GET"));

        Assert.Null(table.Matched("orders", "GET"));
        Assert.Null(table.Matched("", "GET"));
    }

    [VerifyTest]
    public void ManyLiteralPathsShareTheOneProbe()
    {
        var routes = new (string, string)[50];

        for (var index = 0; index < routes.Length; index++)
        {
            routes[index] = ("/tenant-" + index + "/orders", "GET");
        }

        var table = Table(routes);

        Assert.Equal("GET /tenant-0/orders", Named(table.Matched("/tenant-0/orders", "GET")));
        Assert.Equal("GET /tenant-49/orders", Named(table.Matched("/tenant-49/orders", "GET")));
        Assert.Null(table.Matched("/tenant-50/orders", "GET"));
    }

    [VerifyTest]
    public void TheHandlerIsBuiltOnceAndOnlyWhenTheRouteIsReached()
    {
        var built = 0;
        var builder = new RuntimeRouteTableBuilder();

        Assert.True(
            builder.TryAdd(
                "/orders",
                "GET",
                path =>
                {
                    built++;

                    return Handler("GET /orders");
                },
                out _
            )
        );

        var table = builder.Build();

        Assert.Equal(0, built);

        var first = table.Matched("/orders", "GET")!.Handler;

        Assert.Same(first, table.Matched("/orders", "GET")!.Handler);
        Assert.Equal(1, built);
    }

    /// <remarks>
    /// The handler is constructed with the path it is served at, which is what
    /// <c>ExecutionRequestHandlerInfo.WithPath</c> exists for. Without it a handler registered at
    /// three paths would report one of them to every filter, every convention and every log line.
    /// </remarks>
    [VerifyTest]
    public void TheHandlerIsToldWhatPathItIsServedAt()
    {
        var builder = new RuntimeRouteTableBuilder();

        Assert.True(builder.TryAdd("/tenant-7/orders/{id}", "GET", Handler, out _));

        var table = builder.Build();

        Assert.Equal(
            "/tenant-7/orders/{id}",
            table.Matched("/tenant-7/orders/1", "GET")!.Handler!.HandlerInfo.Path
        );
    }

    // ---- registration failures ----------------------------------------------

    [VerifyTest]
    [Row("orders", "start with '/'")]
    [Row("", "cannot be empty")]
    [Row("/v{major}/orders", "shares a segment")]
    [Row("/orders/{}", "no name")]
    [Row("/orders/{id?}", "optional")]
    [Row("/orders/{id=5}", "default")]
    [Row("/orders/{id", "shares a segment")]
    [Row("/{id}/orders/{id}", "more than once")]
    [Row("/{*rest}/orders", "catch-all")]
    [Row("/orders//lines", "empty segment")]
    [Row("/orders/{id:isbn}", "nothing declares a route constraint")]
    [Row("/orders/{id:int(3)}", "takes no arguments")]
    [Row("/orders/{id:range(3)}", "does not take 1")]
    [Row("/orders/{id:min(x)}", "whole numbers")]
    [Row("/orders/{a{b}", "nested brace")]
    [Row("/orders/{id:}", "empty constraint")]
    public void ATemplateThatIsNotARouteIsReported(string template, string expected)
    {
        var builder = new RuntimeRouteTableBuilder();

        Assert.False(builder.TryAdd(template, "GET", Handler, out var error));
        Assert.Contains(expected, error);
    }

    [VerifyTest]
    public void ARouteWithNoVerbIsReported()
    {
        var builder = new RuntimeRouteTableBuilder();

        Assert.False(builder.TryAdd("/orders", "", Handler, out var error));
        Assert.Contains("registered with no verb", error);
    }

    [VerifyTest]
    public void TwoRoutesAtOnePathUnderOneVerbAreReported()
    {
        var builder = new RuntimeRouteTableBuilder();

        Assert.True(builder.TryAdd("/orders/{id:int}", "GET", Handler, out _));
        Assert.False(builder.TryAdd("/orders/{orderId:int}", "GET", Handler, out var error));
        Assert.Contains("could never be reached", error);
    }

    [VerifyTest]
    public void TheSamePathUnderTwoVerbsIsNotAmbiguous()
    {
        var builder = new RuntimeRouteTableBuilder();

        Assert.True(builder.TryAdd("/orders/{id}", "GET", Handler, out _));
        Assert.True(builder.TryAdd("/orders/{id}", "DELETE", Handler, out _));
    }

    [VerifyTest]
    public void ADeclaredConstraintIsCalled()
    {
        var builder = new RuntimeRouteTableBuilder(
            constraints: new Dictionary<string, RouteConstraintTest>
            {
                { "isbn", static value => value.Length == 13 },
            }
        );

        Assert.True(builder.TryAdd("/books/{code:isbn}", "GET", Handler, out _));

        var table = builder.Build();

        Assert.NotNull(table.Matched("/books/9780306406157", "GET"));
        Assert.Null(table.Matched("/books/short", "GET"));
    }

    // ---- helpers ------------------------------------------------------------

    private static RuntimeRouteTable Table(params (string Template, string Method)[] routes) =>
        Table(false, routes);

    private static RuntimeRouteTable Table(
        bool caseInsensitive,
        params (string Template, string Method)[] routes
    )
    {
        var builder = new RuntimeRouteTableBuilder(caseInsensitive);

        foreach (var route in routes)
        {
            Assert.True(
                builder.TryAdd(
                    route.Template,
                    route.Method,
                    _ => Handler(route.Method + " " + route.Template),
                    out var error
                ),
                error
            );
        }

        return builder.Build();
    }

    private static string? Named(RequestHandlerInfo? matched) =>
        ((StubHandler?)matched?.Handler)?.Name;

    private static IExecutionRequestHandler Handler(string name) => new StubHandler(name, name);

    /// <summary>
    /// Stands in for a generated handler. The matcher never runs one - it hands the handler to
    /// <c>WebExecutionHandlerService</c>, which builds the chain - so a stub is the whole of what
    /// these tests need.
    /// </summary>
    private sealed class StubHandler : IExecutionRequestHandler
    {
        public StubHandler(string name, string path)
        {
            Name = name;
            HandlerInfo = new ExecutionRequestHandlerInfo(
                path,
                "GET",
                typeof(StubHandler),
                nameof(Name)
            );
        }

        public string Name { get; }

        public IExecutionRequestHandlerInfo HandlerInfo { get; }

        public IExecutionChain GetExecutionChain(IExecutionContext context) =>
            throw new NotSupportedException();
    }
}
