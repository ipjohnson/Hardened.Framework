using Hardened.Requests.Abstract.Caching;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Headers;
using Hardened.Requests.Abstract.PathTokens;
using Hardened.Requests.Runtime.Execution;
using Hardened.Requests.Runtime.QueryString;
using Hardened.Requests.Testing;
using Hardened.Web.Runtime.Caching;
using Hardened.Web.Runtime.Responses;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using NSubstitute;
using Xunit;

namespace Hardened.Web.Runtime.Tests.Caching;

/// <summary>
/// What the HTTP strategies put in a cache key, and what they refuse to be built from.
/// </summary>
public class CacheKeyProviderTests
{
    private static IExecutionContext Context(
        IDictionary<string, string>? query = null,
        IDictionary<string, StringValues>? headers = null,
        PathTokenCollection pathTokens = default
    )
    {
        var provider = new ServiceCollection().BuildServiceProvider();

        var request = new TestExecutionRequest(
            "GET",
            "/catalog",
            "application/json",
            new SimpleQueryStringCollection(query)
        )
        {
            Headers = headers ?? new Dictionary<string, StringValues>(),
        };

        request.PathTokens = pathTokens;

        return new TestExecutionContext(
            provider,
            provider,
            Substitute.For<IKnownServices>(),
            request,
            new TestExecutionResponse(new MemoryStream()),
            CancellationToken.None
        );
    }

    private static async Task<string?> KeyOf(
        ICacheKeyProvider provider,
        IExecutionContext context
    ) => await provider.Key(context);

    #region VaryByQuery

    [VerifyTest]
    public async Task VaryByQueryReadsTheKeysItWasNamed()
    {
        var context = Context(
            query: new Dictionary<string, string> { { "culture", "en-GB" }, { "region", "eu" } }
        );

        var key = await KeyOf(VaryByQuery.Create(["culture", "region"]), context);

        Assert.Equal("culture=en-GB&region=eu&", key);
    }

    /// <summary>
    /// Named keys rather than the whole query string. A cache keyed on everything is one a caller
    /// misses at will by adding a parameter nothing reads.
    /// </summary>
    [VerifyTest]
    public async Task VaryByQueryIgnoresAKeyItWasNotNamed()
    {
        var withExtra = Context(
            query: new Dictionary<string, string>
            {
                { "culture", "en-GB" },
                { "utm_source", "somewhere" },
            }
        );

        var without = Context(query: new Dictionary<string, string> { { "culture", "en-GB" } });

        Assert.Equal(
            await KeyOf(VaryByQuery.Create(["culture"]), without),
            await KeyOf(VaryByQuery.Create(["culture"]), withExtra)
        );
    }

    /// <summary>
    /// The name is in the key as well as the value, so two keys whose values would concatenate the
    /// same way stay distinct.
    /// </summary>
    [VerifyTest]
    public async Task VaryByQueryDistinguishesValuesThatWouldConcatenateAlike()
    {
        var first = Context(query: new Dictionary<string, string> { { "a", "xy" }, { "b", "" } });
        var second = Context(query: new Dictionary<string, string> { { "a", "x" }, { "b", "y" } });

        Assert.NotEqual(
            await KeyOf(VaryByQuery.Create(["a", "b"]), first),
            await KeyOf(VaryByQuery.Create(["a", "b"]), second)
        );
    }

    [VerifyTest]
    public async Task VaryByQueryTreatsAnAbsentKeyAsEmpty()
    {
        var context = Context(query: new Dictionary<string, string>());

        Assert.Equal("culture=&", await KeyOf(VaryByQuery.Create(["culture"]), context));
    }

    /// <summary>
    /// With no names, the keys are the ones the operation binds, which the generator puts on the
    /// handler info. A query value the operation does not bind stays out of the key.
    /// </summary>
    [VerifyTest]
    public async Task VaryByQueryWithNoKeysReadsTheKeysTheOperationBinds()
    {
        var context = Context(
            query: new Dictionary<string, string>
            {
                { "cursor", "abc" },
                { "category", "tea" },
                { "utm_source", "somewhere" },
            }
        );

        context.HandlerInfo = Handler(queryParameters: ["category", "cursor"]);

        Assert.Equal("category=tea&cursor=abc&", await KeyOf(VaryByQuery.Create([]), context));
    }

    /// <summary>
    /// Page 2 is not served page 1's entry, which is what the 0.41 trial saw with a misspelt key.
    /// </summary>
    [VerifyTest]
    public async Task VaryByQueryWithNoKeysTellsTwoPagesApart()
    {
        var first = Context(query: new Dictionary<string, string> { { "cursor", "" } });
        var second = Context(query: new Dictionary<string, string> { { "cursor", "next" } });

        first.HandlerInfo = second.HandlerInfo = Handler(queryParameters: ["cursor"]);

        Assert.NotEqual(
            await KeyOf(VaryByQuery.Create([]), first),
            await KeyOf(VaryByQuery.Create([]), second)
        );
    }

    [VerifyTest]
    public async Task VaryByQueryWithNoKeysOnAnOperationBindingNoneKeysAsEmpty()
    {
        var context = Context(query: new Dictionary<string, string> { { "page", "2" } });

        context.HandlerInfo = Handler();

        Assert.Equal("", await KeyOf(VaryByQuery.Create([]), context));
    }

    private static ExecutionRequestHandlerInfo Handler(string[]? queryParameters = null) =>
        new(
            "/catalog",
            "GET",
            typeof(CacheKeyProviderTests),
            "Browse",
            queryParameters: queryParameters
        );

    #endregion

    #region VaryByHeader

    [VerifyTest]
    public async Task VaryByHeaderReadsTheHeadersItWasNamed()
    {
        var context = Context(
            headers: new Dictionary<string, StringValues>
            {
                { "Accept-Language", new StringValues("en-GB") },
            }
        );

        Assert.Equal(
            "Accept-Language=en-GB&",
            await KeyOf(VaryByHeader.Create(["Accept-Language"]), context)
        );
    }

    /// <summary>
    /// Header names are case-insensitive over the wire. API Gateway's HTTP API delivers them
    /// lowercased, and a key that read one as absent would store one entry per casing.
    /// </summary>
    [VerifyTest]
    public async Task VaryByHeaderReadsAHeaderWhateverItsCasing()
    {
        var lowercased = Context(
            headers: new Dictionary<string, StringValues>
            {
                { "accept-language", new StringValues("en-GB") },
            }
        );

        Assert.Equal(
            "Accept-Language=en-GB&",
            await KeyOf(VaryByHeader.Create(["Accept-Language"]), lowercased)
        );
    }

    /// <summary>
    /// A response varying on a header that does not say so is one a shared cache in front of this
    /// service serves to the wrong caller. ASP.NET Core's <c>VaryByHeaderNames</c> does not write
    /// this.
    /// </summary>
    [VerifyTest]
    public async Task VaryByHeaderWritesVaryOnTheResponse()
    {
        var context = Context();

        await KeyOf(VaryByHeader.Create(["Accept-Language", "Accept-Encoding"]), context);

        Assert.Equal(
            "Accept-Language, Accept-Encoding",
            context.Response.Headers[KnownHeaders.Vary]
        );
    }

    [VerifyTest]
    public void VaryByHeaderNeedsAtLeastOneName()
    {
        Assert.Throws<ArgumentException>(() => VaryByHeader.Create([]));
    }

    /// <summary>
    /// A response keyed on a session has one caller, so the entry is never hit and the name reads as
    /// though it might be.
    /// </summary>
    [VerifyTest]
    public void VaryByHeaderRefusesCookie()
    {
        var exception = Assert.Throws<ArgumentException>(() => VaryByHeader.Create(["cookie"]));

        Assert.Contains("Cookie", exception.Message);
    }

    #endregion

    #region VaryByRoute

    [VerifyTest]
    public async Task VaryByRouteReadsEveryToken()
    {
        var tokens = new PathTokenCollection(["ownerId", "petId"]);

        tokens.SetValue(0, "7");
        tokens.SetValue(1, "3");

        Assert.Equal(
            "ownerId=7&petId=3&",
            await KeyOf(VaryByRoute.Create([]), Context(pathTokens: tokens))
        );
    }

    /// <summary>
    /// A route with no tokens keys on the route alone, which the filter already puts in front of
    /// every key. That is a cache of one entry, which is what a collection endpoint should have.
    /// </summary>
    [VerifyTest]
    public async Task ARouteWithNoTokensKeysAsEmpty()
    {
        Assert.Equal(string.Empty, await KeyOf(VaryByRoute.Create([]), Context()));
    }

    [VerifyTest]
    public void VaryByRouteTakesNoValues()
    {
        var exception = Assert.Throws<ArgumentException>(() => VaryByRoute.Create(["culture"]));

        Assert.Contains("VaryByQuery", exception.Message);
    }

    #endregion
}
