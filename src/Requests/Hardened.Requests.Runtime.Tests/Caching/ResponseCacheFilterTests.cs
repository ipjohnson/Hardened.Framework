using System.Text;
using Hardened.Requests.Abstract.Authorization;
using Hardened.Requests.Abstract.Caching;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Headers;
using Hardened.Requests.Runtime.Caching;
using Hardened.Requests.Runtime.Tests.Support;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Hardened.Requests.Runtime.Tests.Caching;

/// <summary>
/// What the filter does with a hit, with a miss, and with a request no strategy will key.
/// </summary>
public class ResponseCacheFilterTests
{
    /// <summary>The unit separator the filter joins composite keys with.</summary>
    private const string Separator = "\u001f";

    private static ResponseCacheFilter Filter(
        int duration = 0,
        params ICacheKeyProvider[] providers
    ) =>
        new(
            providers.Length == 0 ? [new CacheTestSupport.FixedKey()] : providers,
            "GET /catalog",
            duration
        );

    private static IExecutionContext Context(CacheTestSupport.RecordingStore store) =>
        Pipeline.Context(configureServices: services =>
            services.AddSingleton<IResponseCacheStore>(store)
        );

    private static string BodyOf(IExecutionContext context)
    {
        var body = (MemoryStream)context.Response.Body;

        return Encoding.UTF8.GetString(body.ToArray());
    }

    /// <summary>
    /// Writes what the handler wrote, and keeps a copy.
    /// </summary>
    [VerifyTest]
    public async Task AMissRunsTheChainAndStoresWhatItProduced()
    {
        var store = new CacheTestSupport.RecordingStore();
        var context = Context(store);

        var chain = Pipeline.Chain(context, Filter(), Writing("catalog"));

        await chain.Next();

        Assert.Equal("catalog", BodyOf(context));
        Assert.Equal("GET /catalog" + Separator + "fixed", Assert.Single(store.Writes).Key);
    }

    /// <summary>
    /// The handler does not run at all, which is the point of sitting ahead of the IO filter rather
    /// than behind it.
    /// </summary>
    [VerifyTest]
    public async Task AHitAnswersWithoutRunningTheChain()
    {
        var store = new CacheTestSupport.RecordingStore();
        var ran = 0;

        var first = Context(store);

        await Pipeline.Chain(first, Filter(), Writing("catalog", () => ran++)).Next();

        var second = Context(store);

        await Pipeline.Chain(second, Filter(), Writing("catalog", () => ran++)).Next();

        Assert.Equal(1, ran);
        Assert.Equal("catalog", BodyOf(second));
    }

    /// <summary>
    /// A stored response carries its status and content type back, not only its bytes.
    /// </summary>
    [VerifyTest]
    public async Task AHitReplaysTheStatusAndContentType()
    {
        var store = new CacheTestSupport.RecordingStore();

        await Pipeline
            .Chain(
                Context(store),
                Filter(),
                new Pipeline.Inline(chain =>
                {
                    chain.Context.Response.Status = 200;
                    chain.Context.Response.ContentType = "application/json";

                    return Task.CompletedTask;
                })
            )
            .Next();

        var second = Context(store);

        await Pipeline.Chain(second, Filter(), Writing("never")).Next();

        Assert.Equal(200, second.Response.Status);
        Assert.Equal("application/json", second.Response.ContentType);
    }

    /// <summary>
    /// The headers the response carried are replayed, so <c>Cache-Control</c> from a
    /// <c>[CacheControl]</c> filter at the same position still reaches a hit - whichever of the two
    /// the sort happened to order first.
    /// </summary>
    [VerifyTest]
    public async Task AHitReplaysTheHeadersTheResponseCarried()
    {
        var store = new CacheTestSupport.RecordingStore();

        await Pipeline
            .Chain(
                Context(store),
                Filter(),
                new Pipeline.Inline(chain =>
                {
                    chain.Context.Response.Headers[KnownHeaders.CacheControl] = new StringValues(
                        "public, max-age=60"
                    );

                    return Task.CompletedTask;
                })
            )
            .Next();

        var second = Context(store);

        await Pipeline.Chain(second, Filter()).Next();

        Assert.Equal("public, max-age=60", second.Response.Headers[KnownHeaders.CacheControl]);
    }

    /// <summary>
    /// A <c>Set-Cookie</c> is about the caller rather than the representation, so it is dropped as
    /// the response is captured. Replaying one hands a second caller the first one's session.
    /// </summary>
    [VerifyTest]
    public async Task ASetCookieIsNeverReplayed()
    {
        var store = new CacheTestSupport.RecordingStore();

        await Pipeline
            .Chain(
                Context(store),
                Filter(),
                new Pipeline.Inline(chain =>
                {
                    chain.Context.Response.Headers[KnownHeaders.SetCookie] = new StringValues(
                        "session=abc"
                    );

                    return Task.CompletedTask;
                })
            )
            .Next();

        var second = Context(store);

        await Pipeline.Chain(second, Filter()).Next();

        Assert.False(second.Response.Headers.ContainsKey(KnownHeaders.SetCookie));
    }

    /// <summary>
    /// A strategy that returns null neither looks the request up nor stores it.
    /// </summary>
    [VerifyTest]
    public async Task ANullKeyLeavesTheRequestUncached()
    {
        var store = new CacheTestSupport.RecordingStore();
        var context = Context(store);

        var chain = Pipeline.Chain(
            context,
            Filter(providers: new CacheTestSupport.Keyed(_ => null)),
            Writing("catalog")
        );

        await chain.Next();

        Assert.Equal("catalog", BodyOf(context));
        Assert.Empty(store.Reads);
        Assert.Empty(store.Writes);
    }

    /// <summary>
    /// Two strategies compose into one key rather than two lookups, and the parts appear in the
    /// order they were declared.
    /// </summary>
    [VerifyTest]
    public async Task TwoStrategiesComposeOneKey()
    {
        var store = new CacheTestSupport.RecordingStore();

        var chain = Pipeline.Chain(
            Context(store),
            Filter(providers: [new CacheTestSupport.FixedKey(), new CacheTestSupport.SecondKey()]),
            Writing("catalog")
        );

        await chain.Next();

        Assert.Equal(
            "GET /catalog" + Separator + "fixed" + Separator + "second",
            Assert.Single(store.Reads)
        );
    }

    /// <summary>
    /// One part of a composite key declining leaves the whole request uncached. There is no partial
    /// key: a response varying on something a strategy could not read must not be shared.
    /// </summary>
    [VerifyTest]
    public async Task OneStrategyDecliningLeavesACompositeRequestUncached()
    {
        var store = new CacheTestSupport.RecordingStore();

        var chain = Pipeline.Chain(
            Context(store),
            Filter(
                providers: [new CacheTestSupport.FixedKey(), new CacheTestSupport.Keyed(_ => null)]
            ),
            Writing("catalog")
        );

        await chain.Next();

        Assert.Empty(store.Reads);
    }

    [VerifyTest]
    public async Task TheDeclaredDurationIsWhatIsStored()
    {
        var store = new CacheTestSupport.RecordingStore();

        await Pipeline.Chain(Context(store), Filter(duration: 300), Writing("catalog")).Next();

        Assert.Equal(TimeSpan.FromSeconds(300), Assert.Single(store.Writes).Duration);
    }

    [VerifyTest]
    public async Task NoDeclaredDurationIsSixtySeconds()
    {
        var store = new CacheTestSupport.RecordingStore();

        await Pipeline.Chain(Context(store), Filter(), Writing("catalog")).Next();

        Assert.Equal(
            TimeSpan.FromSeconds(ResponseCacheFilter.DefaultDuration),
            Assert.Single(store.Writes).Duration
        );
    }

    /// <summary>
    /// A failure is about the moment rather than the resource. Storing one serves it for a minute
    /// after whatever caused it has gone away.
    /// </summary>
    [VerifyTest]
    [Row(404)]
    [Row(500)]
    [Row(302)]
    [Row(304)]
    public async Task OnlyA200IsStored(int status)
    {
        var store = new CacheTestSupport.RecordingStore();

        await Pipeline
            .Chain(
                Context(store),
                Filter(),
                new Pipeline.Inline(chain =>
                {
                    chain.Context.Response.Status = status;

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Empty(store.Writes);
    }

    /// <summary>
    /// A handler that threw is not stored, and the response the exception path wrote still reaches
    /// the client - the buffer is copied out in a <c>finally</c>, so a failure is not an empty body.
    /// </summary>
    [VerifyTest]
    public async Task AFailedResponseIsWrittenAndNotStored()
    {
        var store = new CacheTestSupport.RecordingStore();
        var context = Context(store);

        await Pipeline
            .Chain(
                context,
                Filter(),
                new Pipeline.Inline(async chain =>
                {
                    await Write(chain.Context, "it broke");

                    chain.Context.Response.ExceptionValue = new InvalidOperationException(
                        "it broke"
                    );
                })
            )
            .Next();

        Assert.Equal("it broke", BodyOf(context));
        Assert.Empty(store.Writes);
    }

    /// <summary>
    /// An exception out of the chain leaves the response written rather than swallowed in a buffer
    /// nobody reads.
    /// </summary>
    [VerifyTest]
    public async Task AThrowingChainStillWritesWhatItHadWritten()
    {
        var store = new CacheTestSupport.RecordingStore();
        var context = Context(store);

        var chain = Pipeline.Chain(
            context,
            Filter(),
            new Pipeline.Inline(async chain =>
            {
                await Write(chain.Context, "partial");

                throw new InvalidOperationException("it broke");
            })
        );

        await Assert.ThrowsAsync<InvalidOperationException>(() => chain.Next());

        Assert.Equal("partial", BodyOf(context));
    }

    /// <summary>
    /// Two handlers keyed the same way do not answer each other's requests, because the handler's
    /// method and path are in front of every key.
    /// </summary>
    [VerifyTest]
    public async Task TwoHandlersKeyedAlikeDoNotShareEntries()
    {
        var store = new CacheTestSupport.RecordingStore();

        var catalog = new ResponseCacheFilter(
            [new CacheTestSupport.FixedKey()],
            "GET /catalog",
            60
        );
        var basket = new ResponseCacheFilter([new CacheTestSupport.FixedKey()], "GET /basket", 60);

        await Pipeline.Chain(Context(store), catalog, Writing("catalog")).Next();

        var second = Context(store);

        await Pipeline.Chain(second, basket, Writing("basket")).Next();

        Assert.Equal("basket", BodyOf(second));
    }

    /// <summary>
    /// The store is the whole opt-in, so a handler that declares caching in an application with no
    /// store says so rather than quietly serving uncached.
    /// </summary>
    /// <remarks>
    /// Recorded on the response rather than thrown. This stage is ahead of the filter that turns a
    /// failure into bytes, and throwing unwound past it - so this message reached the log and the
    /// caller got a 500 with Content-Length: 0.
    /// </remarks>
    [VerifyTest]
    public async Task NoRegisteredStoreNamesTheHandler()
    {
        var context = Pipeline.Context();

        await Pipeline.Chain(context, Filter(), Writing("catalog")).Next();

        var exception = Assert.IsType<ResponseCacheStoreMissingException>(
            context.Response.ExceptionValue
        );

        Assert.Equal("GET /catalog", exception.Handler);
        Assert.Contains("Hardened.Requests.Caching.Memory", exception.Message);
    }

    /// <summary>
    /// And the chain continues, which is what lets the serialization filter write the failure as
    /// the framework's error envelope instead of a bodyless 500.
    /// </summary>
    [VerifyTest]
    public async Task NoRegisteredStoreStillReachesTheFilterThatWritesIt()
    {
        var reached = false;

        await Pipeline
            .Chain(
                Pipeline.Context(),
                Filter(),
                new Pipeline.Inline(_ =>
                {
                    reached = true;

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.True(reached);
    }

    /// <summary>
    /// The header that made every cache hit malformed on a real socket, found in the
    /// 0.19.0-rc1000 trial.
    /// </summary>
    /// <remarks>
    /// A host frames a response with no <c>Content-Length</c> as <c>Transfer-Encoding: chunked</c>
    /// and puts that header on the response it is writing. The capture kept it, and the hit
    /// re-declared chunked framing and then wrote the stored bytes unframed - zero body on Kestrel,
    /// a protocol error on ASP.NET Core. <c>ITestWebApp</c> has no transport, so nothing in this
    /// repository could see it.
    /// </remarks>
    [VerifyTest]
    [Row(KnownHeaders.TransferEncoding, "chunked")]
    [Row(KnownHeaders.ContentLength, "149")]
    [Row(KnownHeaders.Connection, "keep-alive")]
    [Row(KnownHeaders.KeepAlive, "timeout=5")]
    [Row(KnownHeaders.Trailer, "Expires")]
    [Row(KnownHeaders.Upgrade, "websocket")]
    [Row(KnownHeaders.Date, "Wed, 03 Sep 2026 09:00:00 GMT")]
    [Row(KnownHeaders.Server, "Kestrel")]
    public async Task ATransportHeaderIsNeverStored(string name, string value)
    {
        var store = new CacheTestSupport.RecordingStore();

        // Set inside the chain, which is where the transport sets it: the body is copied to the
        // real stream in CaptureAndStore's finally, and framing is decided by that write.
        await Pipeline
            .Chain(
                Context(store),
                Filter(),
                new Pipeline.Inline(chain =>
                {
                    chain.Context.Response.Headers[name] = new StringValues(value);

                    return Task.CompletedTask;
                })
            )
            .Next();

        var second = Context(store);

        await Pipeline.Chain(second, Filter()).Next();

        Assert.False(second.Response.Headers.ContainsKey(name));
    }

    /// <summary>
    /// A header the response already carried belongs to the request that carried it, not to the
    /// representation.
    /// </summary>
    /// <remarks>
    /// The filters that write these sit ahead of this stage, so they run on a hit as well as on a
    /// miss and write the current request's value. Storing one froze the first caller's
    /// <c>X-Correlation-Id</c> onto every later caller for the whole duration, and did the same to
    /// <c>RateLimit-Remaining</c>.
    /// </remarks>
    [VerifyTest]
    public async Task AHeaderTheChainDidNotWriteIsNotStored()
    {
        var store = new CacheTestSupport.RecordingStore();
        var first = Context(store);

        first.Response.Headers["X-Correlation-Id"] = new StringValues("first");

        await Pipeline.Chain(first, Filter(), Writing("catalog")).Next();

        var second = Context(store);

        second.Response.Headers["X-Correlation-Id"] = new StringValues("second");

        await Pipeline.Chain(second, Filter()).Next();

        Assert.Equal("second", second.Response.Headers["X-Correlation-Id"]);
    }

    /// <summary>
    /// A header the chain changed is stored, because a miss would have changed it the same way.
    /// </summary>
    [VerifyTest]
    public async Task AHeaderTheChainChangedIsStored()
    {
        var store = new CacheTestSupport.RecordingStore();
        var first = Context(store);

        first.Response.Headers[KnownHeaders.CacheControl] = new StringValues("no-store");

        await Pipeline
            .Chain(
                first,
                Filter(),
                new Pipeline.Inline(chain =>
                {
                    chain.Context.Response.Headers[KnownHeaders.CacheControl] = new StringValues(
                        "public, max-age=60"
                    );

                    return Task.CompletedTask;
                })
            )
            .Next();

        var second = Context(store);

        second.Response.Headers[KnownHeaders.CacheControl] = new StringValues("no-store");

        await Pipeline.Chain(second, Filter()).Next();

        Assert.Equal("public, max-age=60", second.Response.Headers[KnownHeaders.CacheControl]);
    }

    /// <summary>
    /// The authorization bypass this filter shipped with, found in the 0.19.0-rc1000 trial.
    /// </summary>
    /// <remarks>
    /// <c>AuthorizationFilter</c> and <c>RateLimitFilter</c> sit ahead of this stage and refuse by
    /// recording the failure and calling <c>Next</c>, so the serialization filter behind can write
    /// it. Replaying a stored 200 over that record answered the refused caller with an entry a
    /// permitted caller had filled.
    /// </remarks>
    [VerifyTest]
    public async Task ARefusedRequestIsNotAnsweredFromTheStore()
    {
        var store = new CacheTestSupport.RecordingStore();

        await Pipeline.Chain(Context(store), Filter(), Writing("secret")).Next();

        var refused = Context(store);

        refused.Response.ExceptionValue = new UnauthorizedAccessException("no grant");

        // The warming request read the store on its way to missing. What matters is what the
        // refused one does, so only its reads are in scope.
        store.Reads.Clear();

        // Nothing stands in for the handler here, because nothing runs one: the serialization
        // filter reads the same record and writes the refusal instead of binding and invoking.
        await Pipeline.Chain(refused, Filter()).Next();

        Assert.Equal("", BodyOf(refused));
        Assert.Empty(store.Reads);
    }

    /// <summary>
    /// The refusal survives the stage, so the filter behind still has one to write.
    /// </summary>
    [VerifyTest]
    public async Task ARefusedRequestKeepsItsRefusal()
    {
        var store = new CacheTestSupport.RecordingStore();
        var refusal = new UnauthorizedAccessException("no grant");
        var context = Context(store);

        context.Response.ExceptionValue = refusal;

        await Pipeline.Chain(context, Filter()).Next();

        Assert.Same(refusal, context.Response.ExceptionValue);
    }

    /// <summary>
    /// A refused request continues down the chain, which is what lets the serialization filter
    /// write the refusal. Returning here instead would answer nothing at all.
    /// </summary>
    [VerifyTest]
    public async Task ARefusedRequestStillReachesTheFilterThatWritesIt()
    {
        var store = new CacheTestSupport.RecordingStore();
        var context = Context(store);
        var reached = false;

        context.Response.ExceptionValue = new UnauthorizedAccessException("no grant");

        await Pipeline
            .Chain(
                context,
                Filter(),
                new Pipeline.Inline(_ =>
                {
                    reached = true;

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.True(reached);
    }

    /// <summary>
    /// Nor does a refused request fill the store. A key computed from a request nobody was allowed
    /// to make is one the next caller would hit.
    /// </summary>
    [VerifyTest]
    public async Task ARefusedRequestIsNotStored()
    {
        var store = new CacheTestSupport.RecordingStore();
        var context = Context(store);

        context.Response.ExceptionValue = new UnauthorizedAccessException("no grant");

        await Pipeline.Chain(context, Filter(), Writing("secret")).Next();

        Assert.Empty(store.Writes);
    }

    /// <summary>
    /// One caller's answer is never handed to another, whatever the handler put in it.
    /// </summary>
    /// <remarks>
    /// The key carries the caller, so the ownership check that did not run on the hit does not need
    /// to: the entry belongs to the caller it was filled for.
    /// </remarks>
    [VerifyTest]
    public async Task PerCallerAnswersEachCallerFromTheirOwnEntry()
    {
        var store = new CacheTestSupport.RecordingStore();

        await Pipeline.Chain(AsCaller(store, "subscriber-one"), PerCaller(), Writing("one")).Next();

        var other = AsCaller(store, "subscriber-two");

        await Pipeline.Chain(other, PerCaller(), Writing("two")).Next();

        Assert.Equal("two", BodyOf(other));
    }

    /// <summary>
    /// And the same caller twice is still a hit, so the feature survives being made safe.
    /// </summary>
    [VerifyTest]
    public async Task PerCallerStillAnswersTheSameCallerFromTheStore()
    {
        var store = new CacheTestSupport.RecordingStore();
        var ran = 0;

        await Pipeline
            .Chain(AsCaller(store, "subscriber-one"), PerCaller(), Writing("one", () => ran++))
            .Next();

        await Pipeline
            .Chain(AsCaller(store, "subscriber-one"), PerCaller(), Writing("one", () => ran++))
            .Next();

        Assert.Equal(1, ran);
    }

    /// <summary>
    /// Two issuers naming the same subject are two callers. An application that accepts more than
    /// one is the application where that matters.
    /// </summary>
    [VerifyTest]
    public async Task PerCallerSeparatesTheSameSubjectFromTwoIssuers()
    {
        var store = new CacheTestSupport.RecordingStore();

        await Pipeline
            .Chain(AsCaller(store, "subject", issuer: "https://first"), PerCaller(), Writing("one"))
            .Next();

        var other = AsCaller(store, "subject", issuer: "https://second");

        await Pipeline.Chain(other, PerCaller(), Writing("two")).Next();

        Assert.Equal("two", BodyOf(other));
    }

    /// <summary>
    /// A caller with no subject has nothing to key on, and the entry that would result is the
    /// shared one this scope exists to refuse. So the request is neither looked up nor stored.
    /// </summary>
    [VerifyTest]
    public async Task PerCallerLeavesACallerWithNoSubjectUncached()
    {
        var store = new CacheTestSupport.RecordingStore();
        var context = Context(store);

        await Pipeline.Chain(context, PerCaller(), Writing("one")).Next();

        Assert.Equal("one", BodyOf(context));
        Assert.Empty(store.Reads);
        Assert.Empty(store.Writes);
    }

    /// <summary>
    /// What makes an entry revalidatable. The tag goes out with the miss, so a client has it to
    /// send back, and into the entry, so a hit carries the same one.
    /// </summary>
    [VerifyTest]
    public async Task AMissIsTaggedWithAValidatorOverTheBytesItStored()
    {
        var store = new CacheTestSupport.RecordingStore();
        var context = Context(store);

        await Pipeline.Chain(context, Filter(), Writing("catalog")).Next();

        var tag = context.Response.Headers[KnownHeaders.ETag].ToString();

        Assert.Matches("^\"[A-Za-z0-9+/=]+\"$", tag);

        var second = Context(store);

        await Pipeline.Chain(second, Filter()).Next();

        Assert.Equal(tag, second.Response.Headers[KnownHeaders.ETag].ToString());
    }

    /// <summary>
    /// A tag names the bytes. The same body under two keys is one representation, and two bodies
    /// under one handler are two.
    /// </summary>
    [VerifyTest]
    public async Task TheTagFollowsTheBytes()
    {
        var store = new CacheTestSupport.RecordingStore();

        var catalog = new ResponseCacheFilter(
            [new CacheTestSupport.FixedKey()],
            "GET /catalog",
            60
        );
        var basket = new ResponseCacheFilter([new CacheTestSupport.FixedKey()], "GET /basket", 60);
        var other = new ResponseCacheFilter([new CacheTestSupport.FixedKey()], "GET /other", 60);

        var first = Context(store);
        var same = Context(store);
        var different = Context(store);

        await Pipeline.Chain(first, catalog, Writing("catalog")).Next();
        await Pipeline.Chain(same, basket, Writing("catalog")).Next();
        await Pipeline.Chain(different, other, Writing("basket")).Next();

        Assert.Equal(
            first.Response.Headers[KnownHeaders.ETag].ToString(),
            same.Response.Headers[KnownHeaders.ETag].ToString()
        );
        Assert.NotEqual(
            first.Response.Headers[KnownHeaders.ETag].ToString(),
            different.Response.Headers[KnownHeaders.ETag].ToString()
        );
    }

    /// <summary>
    /// A handler's own validator knows more than a hash does - its version changes when the
    /// resource does, not when the serializer does - so it is kept, on the miss and in the entry.
    /// </summary>
    [VerifyTest]
    public async Task AHandlerThatSetsItsOwnTagKeepsIt()
    {
        var store = new CacheTestSupport.RecordingStore();
        var first = Context(store);

        await Pipeline
            .Chain(
                first,
                Filter(),
                new Pipeline.Inline(async chain =>
                {
                    chain.Context.Response.Headers[KnownHeaders.ETag] = new StringValues("\"v7\"");

                    await Write(chain.Context, "catalog");
                })
            )
            .Next();

        var second = Context(store);

        await Pipeline.Chain(second, Filter()).Next();

        Assert.Equal("\"v7\"", first.Response.Headers[KnownHeaders.ETag]);
        Assert.Equal("\"v7\"", second.Response.Headers[KnownHeaders.ETag]);
    }

    /// <summary>
    /// A response that is not stored is not a representation anyone will revalidate, so it gets no
    /// tag either.
    /// </summary>
    [VerifyTest]
    [Row(404)]
    [Row(500)]
    public async Task AResponseThatIsNotStoredIsNotTagged(int status)
    {
        var store = new CacheTestSupport.RecordingStore();
        var context = Context(store);

        await Pipeline
            .Chain(
                context,
                Filter(),
                new Pipeline.Inline(async chain =>
                {
                    chain.Context.Response.Status = status;

                    await Write(chain.Context, "gone");
                })
            )
            .Next();

        Assert.False(context.Response.Headers.ContainsKey(KnownHeaders.ETag));
    }

    private static ResponseCacheFilter PerCaller() =>
        new([new CacheTestSupport.FixedKey()], "GET /catalog", 60, CacheScope.PerCaller);

    private static IExecutionContext AsCaller(
        CacheTestSupport.RecordingStore store,
        string subject,
        string? issuer = null
    )
    {
        var context = Context(store);

        context.CallerPrincipal = new CallerPrincipal("test", subject: subject, issuer: issuer);

        return context;
    }

    #region the representation

    /// <summary>An operation offering two representations, keyed and negotiated over them.</summary>
    private static ResponseCacheFilter Negotiating() =>
        new(
            [new CacheTestSupport.FixedKey()],
            "GET /catalog",
            60,
            declared: ["application/json", "application/x-msgpack"]
        );

    private static IExecutionContext Asking(
        CacheTestSupport.RecordingStore store,
        string? accept
    ) =>
        Pipeline.Context(
            accept: accept,
            configureServices: services => services.AddSingleton<IResponseCacheStore>(store)
        );

    /// <summary>
    /// The blocker. One caller filled the entry and the next got that caller's representation.
    /// </summary>
    /// <remarks>
    /// Not a miss and not a 406 - a 200 carrying the other representation, under the other content
    /// type. The two features this composes, response caching and content negotiation, did not.
    /// </remarks>
    [VerifyTest]
    public async Task TwoRepresentationsDoNotShareAnEntry()
    {
        var store = new CacheTestSupport.RecordingStore();

        var json = Asking(store, "application/json");

        await Pipeline.Chain(json, Negotiating(), Writing("{\"rate\":1}")).Next();

        var packed = Asking(store, "application/x-msgpack");

        await Pipeline.Chain(packed, Negotiating(), Writing("packed")).Next();

        Assert.Equal("packed", BodyOf(packed));
        Assert.Equal(2, store.Writes.Count);
        Assert.NotEqual(store.Writes[0].Key, store.Writes[1].Key);
    }

    /// <summary>And each representation still gets its own hit.</summary>
    [VerifyTest]
    public async Task EachRepresentationHitsItsOwnEntry()
    {
        var store = new CacheTestSupport.RecordingStore();
        var ran = 0;

        await Pipeline
            .Chain(Asking(store, "application/json"), Negotiating(), Writing("json", () => ran++))
            .Next();

        await Pipeline
            .Chain(
                Asking(store, "application/x-msgpack"),
                Negotiating(),
                Writing("packed", () => ran++)
            )
            .Next();

        var again = Asking(store, "application/json");

        await Pipeline.Chain(again, Negotiating(), Writing("json", () => ran++)).Next();

        Assert.Equal(2, ran);
        Assert.Equal("json", BodyOf(again));
    }

    /// <summary>
    /// Two headers that negotiate to the same representation share one entry, rather than each
    /// getting its own because they were spelled differently.
    /// </summary>
    /// <remarks>
    /// What keying on the negotiated type buys over keying on the header. A browser's
    /// <c>Accept</c> and a client's bare one reach the same representation and are one entry.
    /// </remarks>
    [VerifyTest]
    public async Task HeadersReachingTheSameRepresentationShareAnEntry()
    {
        var store = new CacheTestSupport.RecordingStore();
        var ran = 0;

        await Pipeline
            .Chain(Asking(store, "application/json"), Negotiating(), Writing("json", () => ran++))
            .Next();

        var verbose = Asking(store, "application/json;q=0.9, text/html, */*");

        await Pipeline.Chain(verbose, Negotiating(), Writing("json", () => ran++)).Next();

        Assert.Equal(1, ran);
        Assert.Equal("json", BodyOf(verbose));
    }

    /// <summary>
    /// A client expressing no preference is answered with the representation the operation leads
    /// with, so it shares that one's entry rather than opening a third.
    /// </summary>
    [VerifyTest]
    [Row("*/*")]
    [Row(null)]
    public async Task NoPreferenceSharesTheLeadRepresentation(string? accept)
    {
        var store = new CacheTestSupport.RecordingStore();
        var ran = 0;

        await Pipeline
            .Chain(Asking(store, "application/json"), Negotiating(), Writing("json", () => ran++))
            .Next();

        var wildcard = Asking(store, accept);

        await Pipeline.Chain(wildcard, Negotiating(), Writing("json", () => ran++)).Next();

        Assert.Equal(1, ran);
        Assert.Equal("json", BodyOf(wildcard));
    }

    /// <summary>
    /// <c>Vary: Accept</c>, so the shared cache in front of this service keys the way the store
    /// just did. Keying correctly here settles one store and says nothing to a CDN.
    /// </summary>
    [VerifyTest]
    public async Task ANegotiatingOperationSaysItVariesOnAccept()
    {
        var store = new CacheTestSupport.RecordingStore();
        var context = Asking(store, "application/json");

        await Pipeline.Chain(context, Negotiating(), Writing("json")).Next();

        Assert.Equal(KnownHeaders.Accept, context.Response.Headers[KnownHeaders.Vary].ToString());
    }

    /// <summary>And on the hit too, because it is a fact about the operation.</summary>
    [VerifyTest]
    public async Task AHitSaysItVariesOnAcceptAsWell()
    {
        var store = new CacheTestSupport.RecordingStore();

        await Pipeline
            .Chain(Asking(store, "application/json"), Negotiating(), Writing("json"))
            .Next();

        var hit = Asking(store, "application/json");

        await Pipeline.Chain(hit, Negotiating(), Writing("json")).Next();

        Assert.Equal(KnownHeaders.Accept, hit.Response.Headers[KnownHeaders.Vary].ToString());
    }

    /// <summary>
    /// An operation with one representation keys and advertises exactly as it did. Vary is what a
    /// shared cache fragments on, so it is not written where nothing varies.
    /// </summary>
    [VerifyTest]
    public async Task OneRepresentationIsUnchanged()
    {
        var store = new CacheTestSupport.RecordingStore();

        var filter = new ResponseCacheFilter(
            [new CacheTestSupport.FixedKey()],
            "GET /catalog",
            60,
            declared: ["application/json"]
        );

        var context = Asking(store, "application/json");

        await Pipeline.Chain(context, filter, Writing("catalog")).Next();

        Assert.Equal("GET /catalog" + Separator + "fixed", Assert.Single(store.Writes).Key);
        Assert.False(context.Response.Headers.ContainsKey(KnownHeaders.Vary));
    }

    /// <summary>
    /// Every caller asking for a representation the operation does not have shares one entry,
    /// rather than each spelling opening its own.
    /// </summary>
    /// <remarks>
    /// They are all answered the same way - a 406 under the strict negotiation mode, the default
    /// serializer under the lenient one - so one entry is the right number. A 406 is not storable,
    /// so under the strict mode the entry is never filled; this drives the filter directly, where
    /// nothing decides a status, to assert the keying rather than the status.
    /// </remarks>
    [VerifyTest]
    public async Task NothingOnOfferIsOneEntry()
    {
        var store = new CacheTestSupport.RecordingStore();
        var ran = 0;

        await Pipeline
            .Chain(Asking(store, "application/pdf"), Negotiating(), Writing("none", () => ran++))
            .Next();

        await Pipeline
            .Chain(Asking(store, "image/png"), Negotiating(), Writing("none", () => ran++))
            .Next();

        Assert.Equal(1, ran);
        Assert.Equal(
            "GET /catalog" + Separator + "\u001e" + Separator + "fixed",
            Assert.Single(store.Writes).Key
        );
    }

    /// <summary>
    /// The representation keys ahead of the strategies, so a handler that also varies on something
    /// of its own gets one entry per pair rather than one per strategy.
    /// </summary>
    [VerifyTest]
    public async Task TheRepresentationComposesWithAStrategy()
    {
        var store = new CacheTestSupport.RecordingStore();

        var filter = new ResponseCacheFilter(
            [new CacheTestSupport.FixedKey()],
            "GET /catalog",
            60,
            declared: ["application/json", "application/x-msgpack"]
        );

        var context = Asking(store, "application/x-msgpack");

        await Pipeline.Chain(context, filter, Writing("packed")).Next();

        Assert.Equal(
            "GET /catalog" + Separator + "application/x-msgpack" + Separator + "fixed",
            Assert.Single(store.Writes).Key
        );
    }

    #endregion

    #region Concurrent misses

    private static ResponseCacheFilter Coalescing() =>
        new([new CacheTestSupport.FixedKey()], "GET /catalog", 0, coalesceMisses: true);

    private static async Task<IExecutionContext> Request(
        CacheTestSupport.RecordingStore store,
        IExecutionFilter filter,
        Func<IExecutionChain, Task> handler
    )
    {
        var context = Context(store);

        await Pipeline.Chain(context, filter, new Pipeline.Inline(handler)).Next();

        return context;
    }

    /// <summary>
    /// Polls, because nothing the filter does can be awaited from outside it.
    /// </summary>
    private static async Task Until(Func<bool> condition)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);

        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException(
                    "The requests never reached the point the test waits for."
                );
            }

            await Task.Delay(10, VerificationGlue.Tests.TestContext.Current!.CancellationToken);
        }
    }

    /// <summary>
    /// Five requests miss one key while the first is still running. The handler runs once, and the
    /// other four are answered with the entry it stored.
    /// </summary>
    [VerifyTest]
    public async Task CoalescedMissesRunTheHandlerOnce(CancellationToken cancellationToken)
    {
        var store = new CacheTestSupport.RecordingStore();
        var filter = Coalescing();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ran = 0;

        var requests = Enumerable
            .Range(0, 5)
            .Select(_ =>
                Task.Run(
                    () =>
                        Request(
                            store,
                            filter,
                            async chain =>
                            {
                                Interlocked.Increment(ref ran);

                                await release.Task;
                                await Write(chain.Context, "catalog");
                            }
                        ),
                    cancellationToken
                )
            )
            .ToArray();

        // Five lookups, and the first request's second one before it runs the handler.
        await Until(() => store.ReadCount == 6);

        release.SetResult();

        var contexts = await Task.WhenAll(requests);

        Assert.Equal(1, ran);
        Assert.All(contexts, context => Assert.Equal("catalog", BodyOf(context)));
        Assert.Single(store.Writes);
    }

    /// <summary>
    /// The default, which the guide documents: each concurrent miss runs the handler.
    /// </summary>
    [VerifyTest]
    public async Task WithoutCoalescingEachConcurrentMissRunsTheHandler(
        CancellationToken cancellationToken
    )
    {
        var store = new CacheTestSupport.RecordingStore();
        var filter = Filter();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ran = 0;

        var requests = Enumerable
            .Range(0, 5)
            .Select(_ =>
                Task.Run(
                    () =>
                        Request(
                            store,
                            filter,
                            async chain =>
                            {
                                Interlocked.Increment(ref ran);

                                await release.Task;
                                await Write(chain.Context, "catalog");
                            }
                        ),
                    cancellationToken
                )
            )
            .ToArray();

        await Until(() => Volatile.Read(ref ran) == 5);

        release.SetResult();

        await Task.WhenAll(requests);

        Assert.Equal(5, store.Writes.Count);
    }

    /// <summary>
    /// A 500 is not stored, so it is not handed to the requests that waited for it. Each of them
    /// runs the handler itself.
    /// </summary>
    [VerifyTest]
    public async Task AWaitingRequestRunsTheHandlerWhenTheFirstStoredNothing(
        CancellationToken cancellationToken
    )
    {
        var store = new CacheTestSupport.RecordingStore();
        var filter = Coalescing();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ran = 0;

        var requests = Enumerable
            .Range(0, 5)
            .Select(_ =>
                Task.Run(
                    () =>
                        Request(
                            store,
                            filter,
                            async chain =>
                            {
                                Interlocked.Increment(ref ran);

                                await release.Task;

                                chain.Context.Response.Status = 500;

                                await Write(chain.Context, "failed");
                            }
                        ),
                    cancellationToken
                )
            )
            .ToArray();

        await Until(() => store.ReadCount == 6);

        release.SetResult();

        var contexts = await Task.WhenAll(requests);

        Assert.Equal(5, ran);
        Assert.All(contexts, context => Assert.Equal(500, context.Response.Status));
        Assert.Empty(store.Writes);
    }

    [VerifyTest]
    public async Task AWaitingRequestThatIsCancelledStopsWaiting(
        CancellationToken cancellationToken
    )
    {
        var store = new CacheTestSupport.RecordingStore();
        var filter = Coalescing();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ran = 0;

        Func<IExecutionChain, Task> handler = async chain =>
        {
            Interlocked.Increment(ref ran);

            await release.Task;
            await Write(chain.Context, "catalog");
        };

        var first = Task.Run(() => Request(store, filter, handler), cancellationToken);

        await Until(() => store.ReadCount == 2);

        using var cancellation = new CancellationTokenSource();

        var waiting = Pipeline.Cancellable(
            cancellation.Token,
            configureServices: services => services.AddSingleton<IResponseCacheStore>(store)
        );
        var second = Task.Run(
            () => Pipeline.Chain(waiting, filter, new Pipeline.Inline(handler)).Next(),
            cancellationToken
        );

        await Until(() => store.ReadCount == 3);

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => second);

        release.SetResult();

        Assert.Equal("catalog", BodyOf(await first));
        Assert.Equal(1, ran);
    }

    /// <summary>
    /// Composed declarations share one key, so one of them asking is enough.
    /// </summary>
    [VerifyTest]
    public async Task CoalescingOnOneComposedDeclarationAppliesToTheKey(
        CancellationToken cancellationToken
    )
    {
        var store = new CacheTestSupport.RecordingStore();
        var declarations = new ICacheResponseDeclaration[]
        {
            new CacheResponseAttribute<CacheTestSupport.FixedKey>(),
            new CacheResponseAttribute<CacheTestSupport.SecondKey> { CoalesceMisses = true },
        };
        var filter = ResponseCacheFilter.Compose(
            CacheTestSupport.Handler(declarations),
            declarations
        );
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var ran = 0;

        var requests = Enumerable
            .Range(0, 3)
            .Select(_ =>
                Task.Run(
                    () =>
                        Request(
                            store,
                            filter,
                            async chain =>
                            {
                                Interlocked.Increment(ref ran);

                                await release.Task;
                                await Write(chain.Context, "catalog");
                            }
                        ),
                    cancellationToken
                )
            )
            .ToArray();

        await Until(() => store.ReadCount == 4);

        release.SetResult();

        await Task.WhenAll(requests);

        Assert.Equal(1, ran);
    }

    #endregion

    private static Pipeline.Inline Writing(string body, Action? onRun = null) =>
        new(async chain =>
        {
            onRun?.Invoke();

            await Write(chain.Context, body);
        });

    private static Task Write(IExecutionContext context, string body)
    {
        var bytes = Encoding.UTF8.GetBytes(body);

        return context.Response.Body.WriteAsync(bytes, 0, bytes.Length, context.CancellationToken);
    }
}
