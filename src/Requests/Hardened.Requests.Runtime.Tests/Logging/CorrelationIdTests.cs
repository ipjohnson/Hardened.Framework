using System.Diagnostics;
using Hardened.Requests.Abstract.Diagnostics;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Runtime.Diagnostics;
using Hardened.Requests.Runtime.Logging;
using Hardened.Requests.Runtime.Middleware;
using Hardened.Requests.Runtime.Tests.Diagnostics;
using Hardened.Requests.Runtime.Tests.Support;
using Hardened.Requests.Testing;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Hardened.Requests.Runtime.Tests.Logging;

/// <summary>
/// One id per request: what it is, where it survives to, and what happens to it when nothing is
/// collecting traces.
///
/// <para>
/// The last is the whole reason this exists rather than "read the trace id".
/// <c>ActivitySource.StartActivity</c> returns null with no listener, so on a machine with no
/// collector there is no trace id at all - which is exactly when somebody reading logs wants an id
/// to group them by.
/// </para>
/// </summary>
[ScheduleGroup(DiagnosticsListenerCollection.Name, MaxParallel = 1, Exclusive = true)]
public class CorrelationIdTests
{
    /// <summary>In ASCII order, so an id sorts as text the way it sorts as a number.</summary>
    private const string Base64Digits =
        "-0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ_abcdefghijklmnopqrstuvwxyz";

    /// <summary>
    /// Listens to the pipeline's source so that spans are actually created, since without a
    /// listener <c>StartActivity</c> returns null and there is nothing to read a trace id from.
    /// </summary>
    private static ActivityListener Listening()
    {
        var listener = new ActivityListener
        {
            ShouldListenTo = source => source.Name == HardenedDiagnostics.SourceName,
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllData,
        };

        ActivitySource.AddActivityListener(listener);

        return listener;
    }

    // ------------------------------------------------------------ the value

    /// <summary>Always present, whatever else is or is not configured.</summary>
    [VerifyTest]
    public void CorrelationId_IsNeverEmpty()
    {
        Assert.False(string.IsNullOrEmpty(Pipeline.Context().CorrelationId));
    }

    /// <summary>
    /// Stable across reads. A property that minted a new value each time would put a different id
    /// on every log line of the same request.
    /// </summary>
    [VerifyTest]
    public void CorrelationId_IsTheSameOnEveryRead()
    {
        var context = Pipeline.Context();

        Assert.Equal(context.CorrelationId, context.CorrelationId);
    }

    /// <summary>Two requests are two ids.</summary>
    [VerifyTest]
    public void CorrelationId_DiffersBetweenRequests()
    {
        Assert.NotEqual(Pipeline.Context().CorrelationId, Pipeline.Context().CorrelationId);
    }

    /// <summary>
    /// Thirteen base64 characters when nothing is tracing, rather than the 32 hex ones a trace id
    /// would have been.
    /// </summary>
    [VerifyTest]
    public void CorrelationId_IsThirteenBase64CharactersWhenNothingIsTracing()
    {
        var id = Pipeline.Context().CorrelationId;

        Assert.Equal(13, id.Length);
        Assert.All(id, c => Assert.True(Base64Digits.Contains(c), $"'{c}' is not a base64 digit"));
    }

    /// <summary>
    /// The leading seven characters are the millisecond the request started, which is what the id
    /// spends over half its length on. Decoded here rather than trusted, because a field that is
    /// off by an epoch or written out backwards still looks like a plausible id.
    /// </summary>
    [VerifyTest]
    public void CorrelationId_LeadsWithTheMillisecondTheRequestStarted()
    {
        var before = DateTimeOffset.UtcNow;
        var id = Pipeline.Context().CorrelationId;
        var after = DateTimeOffset.UtcNow;

        var stamped = DateTimeOffset.FromUnixTimeMilliseconds(DecodeMillisecond(id));

        Assert.InRange(stamped, before.AddSeconds(-2), after.AddSeconds(2));
    }

    /// <summary>
    /// That leading field is the clock and not more counter, so it advances with elapsed time
    /// rather than with the number of ids issued.
    /// </summary>
    [VerifyTest]
    public async Task CorrelationId_LeadsWithTheClockRatherThanMoreCounter(
        CancellationToken cancellationToken
    )
    {
        var first = CorrelationIdentifier.ForCurrentTrace();

        await Task.Delay(25, cancellationToken);

        var second = CorrelationIdentifier.ForCurrentTrace();

        Assert.InRange(DecodeMillisecond(second) - DecodeMillisecond(first), 15, 5_000);
    }

    /// <summary>
    /// With a collector attached, the correlation id <em>is</em> the trace id - so a log line and
    /// the span for the same request carry the same string and nobody has to join two identifiers.
    /// </summary>
    [VerifyTest]
    public void CorrelationId_IsTheTraceIdWhenSomethingIsTracing()
    {
        using var listener = Listening();

        var context = Pipeline.Context();
        var logger = new RequestLogger(Pipeline.Logger<RequestLogger>());

        logger.RequestBegin(context);

        var traceId = Activity.Current?.TraceId.ToHexString();

        Assert.NotNull(traceId);
        Assert.Equal(traceId, context.CorrelationId);

        logger.RequestEnd(context);
    }

    /// <summary>
    /// And with nothing listening there is still an id. This is the case the trace id cannot cover.
    /// </summary>
    [VerifyTest]
    public void CorrelationId_IsStillIssuedWhenNothingIsTracing()
    {
        var context = Pipeline.Context();
        var logger = new RequestLogger(Pipeline.Logger<RequestLogger>());

        logger.RequestBegin(context);

        Assert.False(string.IsNullOrEmpty(context.CorrelationId));

        logger.RequestEnd(context);
    }

    /// <summary>
    /// A fork is the same request. <c>Clone</c> carries the id for the same reason it carries the
    /// caller - a retried or forked chain reporting a second id would split one request's logs.
    /// </summary>
    [VerifyTest]
    public void CorrelationId_SurvivesClone()
    {
        var context = Pipeline.Context();

        Assert.Equal(context.CorrelationId, context.Clone().CorrelationId);
    }

    /// <summary>Including when the clone replaces the request and response.</summary>
    [VerifyTest]
    public void CorrelationId_SurvivesCloneThatReplacesRequestAndResponse()
    {
        var context = Pipeline.Context();
        var clone = context.Clone(request: context.Request.Clone(path: "/elsewhere"));

        Assert.Equal(context.CorrelationId, clone.CorrelationId);
    }

    // ------------------------------------------------------------- the scope

    /// <summary>
    /// Every line written while the request runs carries the id, including lines this class knows
    /// nothing about - which is the point of using a scope rather than a message parameter.
    /// </summary>
    [VerifyTest]
    public void RequestBegin_PutsTheCorrelationIdInScopeForEveryLogLine()
    {
        var provider = new ScopeCapturingProvider();
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(provider));

        var context = Pipeline.Context();
        var logger = new RequestLogger(factory.CreateLogger<RequestLogger>());

        logger.RequestBegin(context);

        // Something the framework did not write.
        factory.CreateLogger("Application").LogInformation("charging card");

        logger.RequestEnd(context);

        Assert.Contains(context.CorrelationId, provider.ScopesFor("charging card"));
    }

    /// <summary>
    /// The scope closes when the request ends, so the id does not leak onto whatever the thread
    /// does next.
    /// </summary>
    [VerifyTest]
    public void RequestEnd_ClosesTheScope()
    {
        var provider = new ScopeCapturingProvider();
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(provider));

        var context = Pipeline.Context();
        var logger = new RequestLogger(factory.CreateLogger<RequestLogger>());

        logger.RequestBegin(context);
        logger.RequestEnd(context);

        factory.CreateLogger("Application").LogInformation("after the request");

        Assert.DoesNotContain(context.CorrelationId, provider.ScopesFor("after the request"));
    }

    /// <summary>
    /// Closed on the uninstrumented path too. The end used to return early when there was no span,
    /// and a request with no span is precisely the one that has a scope worth closing.
    /// </summary>
    [VerifyTest]
    public void RequestEnd_ClosesTheScopeEvenWithNoSpan()
    {
        var provider = new ScopeCapturingProvider();
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(provider));

        var context = Pipeline.Context();
        var logger = new RequestLogger(factory.CreateLogger<RequestLogger>());

        // No listener, so StartActivity returns null and no span is stored.
        logger.RequestBegin(context);
        logger.RequestEnd(context);

        factory.CreateLogger("Application").LogInformation("afterwards");

        Assert.DoesNotContain(context.CorrelationId, provider.ScopesFor("afterwards"));
    }

    // ------------------------------------------------------------ the header

    /// <summary>The caller gets the id back, so they can quote it.</summary>
    [VerifyTest]
    public async Task CorrelationHeaderFilter_PutsTheIdOnTheResponse()
    {
        var context = Pipeline.Context();

        await Pipeline.Chain(context, new CorrelationHeaderFilter()).Next();

        Assert.Equal(
            context.CorrelationId,
            context.Response.Headers[CorrelationHeaderFilter.HeaderName].ToString()
        );
    }

    /// <summary>
    /// Set on the way in, so a filter that refuses the request without calling <c>Next</c> - a rate
    /// limiter's 429, a rejected preflight - still comes back with an id. Those are the responses
    /// somebody is most likely to ask about.
    /// </summary>
    [VerifyTest]
    public async Task CorrelationHeaderFilter_SetsTheHeaderEvenWhenTheRequestIsRefused()
    {
        var context = Pipeline.Context();

        await Pipeline
            .Chain(
                context,
                new CorrelationHeaderFilter(),
                new Pipeline.Inline(chain =>
                {
                    chain.Context.Response.Status = 429;

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Equal(429, context.Response.Status);
        Assert.Equal(
            context.CorrelationId,
            context.Response.Headers[CorrelationHeaderFilter.HeaderName].ToString()
        );
    }

    /// <summary>The header name is configurable for a deployment that already has a convention.</summary>
    [VerifyTest]
    public async Task CorrelationHeaderFilter_HonoursAConfiguredHeaderName()
    {
        var context = Pipeline.Context();

        await Pipeline.Chain(context, new CorrelationHeaderFilter("X-Request-Id")).Next();

        Assert.Equal(context.CorrelationId, context.Response.Headers["X-Request-Id"].ToString());
    }

    /// <summary>
    /// Seeded into every middleware chain, so no host has to remember - the same reason the
    /// response finalizer is.
    /// </summary>
    [VerifyTest]
    public async Task MiddlewareService_ReturnsTheIdWithoutAnyHostRegisteringTheFilter()
    {
        var context = Pipeline.Context();
        var service = new MiddlewareService();

        await service.GetExecutionChain(context).Next();

        Assert.Equal(
            context.CorrelationId,
            context.Response.Headers[CorrelationHeaderFilter.HeaderName].ToString()
        );
    }

    // ------------------------------------------------------- the caller's id

    private const string Traceparent = "00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01";

    private const string TraceparentTraceId = "4bf92f3577b34da6a3ce929d0e0e4736";

    /// <summary>A context whose request carries <paramref name="headers"/>.</summary>
    private static IExecutionContext ContextWith(params (string Name, StringValues Value)[] headers)
    {
        var context = Pipeline.Context();

        ((TestExecutionRequest)context.Request).Headers = headers.ToDictionary(
            header => header.Name,
            header => header.Value,
            StringComparer.OrdinalIgnoreCase
        );

        return context;
    }

    private static void AssertMinted(string id)
    {
        Assert.Equal(13, id.Length);
        Assert.All(id, c => Assert.True(Base64Digits.Contains(c), $"'{c}' is not a base64 digit"));
    }

    /// <summary>
    /// A caller's own id is the request's id, so a client can find its request in the service's
    /// logs by the value it already logged.
    /// </summary>
    [VerifyTest]
    public void CorrelationId_IsTheCallersWellFormedCorrelationId()
    {
        var context = ContextWith((CorrelationHeaderFilter.HeaderName, "my-trace-123"));

        Assert.Equal("my-trace-123", context.CorrelationId);
    }

    /// <summary>Every character class the check allows, and both ends of the length range.</summary>
    [VerifyTest]
    [Row("a")]
    [Row("AZaz09._:-")]
    [Row("0f8fad5b-d9cb-469f-a165-70867728950e")]
    [Row("urn:order:42.attempt_3")]
    public void CorrelationId_AcceptsEveryWellFormedShape(string supplied)
    {
        var context = ContextWith((CorrelationHeaderFilter.HeaderName, supplied));

        Assert.Equal(supplied, context.CorrelationId);
    }

    /// <summary>128 characters is the longest value that is used.</summary>
    [VerifyTest]
    public void CorrelationId_AcceptsOneHundredAndTwentyEightCharacters()
    {
        var supplied = new string('a', CorrelationIdentifier.MaxLength);

        Assert.Equal(
            supplied,
            ContextWith((CorrelationHeaderFilter.HeaderName, supplied)).CorrelationId
        );
    }

    /// <summary>
    /// A malformed value is replaced by a minted id. It is written to every log line and to a
    /// response header, so echoing it would let a client inject into both.
    /// </summary>
    [VerifyTest]
    [Row("")]
    [Row("has space")]
    [Row("line\r\nSet-Cookie: session=stolen")]
    [Row("tab\there")]
    [Row("caf\u00e9")]
    [Row("a,b")]
    [Row("<script>")]
    [Row("a/b")]
    [Row("{\"json\":1}")]
    public void CorrelationId_ReplacesAMalformedCorrelationId(string supplied)
    {
        var id = ContextWith((CorrelationHeaderFilter.HeaderName, supplied)).CorrelationId;

        Assert.NotEqual(supplied, id);
        AssertMinted(id);
    }

    /// <summary>One character past the limit is replaced, not truncated.</summary>
    [VerifyTest]
    public void CorrelationId_ReplacesAnIdLongerThanOneHundredAndTwentyEightCharacters()
    {
        var supplied = new string('a', CorrelationIdentifier.MaxLength + 1);

        AssertMinted(ContextWith((CorrelationHeaderFilter.HeaderName, supplied)).CorrelationId);
    }

    /// <summary>A header sent twice names no single id, so neither value is used.</summary>
    [VerifyTest]
    public void CorrelationId_IgnoresACorrelationIdSentTwice()
    {
        var context = ContextWith(
            (CorrelationHeaderFilter.HeaderName, new StringValues(["first", "second"]))
        );

        AssertMinted(context.CorrelationId);
    }

    /// <summary>
    /// A well-formed <c>traceparent</c> names the caller's trace, and its trace id is the request's
    /// id ahead of an <c>X-Correlation-Id</c>.
    /// </summary>
    [VerifyTest]
    public void CorrelationId_IsTheTraceparentsTraceIdAheadOfTheCorrelationId()
    {
        var context = ContextWith(
            ("traceparent", Traceparent),
            (CorrelationHeaderFilter.HeaderName, "my-trace-123")
        );

        Assert.Equal(TraceparentTraceId, context.CorrelationId);
    }

    /// <summary>A well-formed <c>traceparent</c> alone is enough.</summary>
    [VerifyTest]
    public void CorrelationId_IsTheTraceparentsTraceId()
    {
        Assert.Equal(TraceparentTraceId, ContextWith(("traceparent", Traceparent)).CorrelationId);
    }

    /// <summary>
    /// A malformed <c>traceparent</c> is ignored, and the caller's <c>X-Correlation-Id</c> is used
    /// instead.
    /// </summary>
    [VerifyTest]
    [Row("00-00000000000000000000000000000000-00f067aa0ba902b7-01")]
    [Row("00-4bf92f3577b34da6a3ce929d0e0e4736-0000000000000000-01")]
    [Row("00-4BF92F3577B34DA6A3CE929D0E0E4736-00f067aa0ba902b7-01")]
    [Row("ff-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7-01")]
    [Row("00-4bf92f3577b34da6a3ce929d0e0e4736-00f067aa0ba902b7")]
    [Row("00-4bf92f3577b34da6a3ce929d0e0e47-00f067aa0ba902b7-01")]
    [Row("not a traceparent")]
    public void CorrelationId_IgnoresAMalformedTraceparent(string traceparent)
    {
        var context = ContextWith(
            ("traceparent", traceparent),
            (CorrelationHeaderFilter.HeaderName, "my-trace-123")
        );

        Assert.Equal("my-trace-123", context.CorrelationId);
    }

    /// <summary>A malformed <c>traceparent</c> and no other header is a minted id.</summary>
    [VerifyTest]
    public void CorrelationId_IsMintedWhenTheOnlyTraceparentIsMalformed()
    {
        AssertMinted(ContextWith(("traceparent", "00-zz-zz-01")).CorrelationId);
    }

    /// <summary>
    /// A span something collects comes first, so a log line and the span it belongs to carry the
    /// same id even when the caller sent headers of its own.
    /// </summary>
    [VerifyTest]
    public void CorrelationId_IsACollectedSpansTraceIdAheadOfTheCallersHeaders()
    {
        using var source = new ActivitySource("Hardened.Tests.CorrelationId");
        using var listener = new ActivityListener
        {
            ShouldListenTo = candidate => ReferenceEquals(candidate, source),
            Sample = (ref ActivityCreationOptions<ActivityContext> _) =>
                ActivitySamplingResult.AllData,
        };

        ActivitySource.AddActivityListener(listener);

        using var span = source.StartActivity("request");

        Assert.NotNull(span);

        var context = ContextWith(
            ("traceparent", Traceparent),
            (CorrelationHeaderFilter.HeaderName, "my-trace-123")
        );

        Assert.Equal(span.TraceId.ToHexString(), context.CorrelationId);
    }

    /// <summary>
    /// The pipeline's own span joins the caller's trace, so with a collector attached the first two
    /// rungs give the same id.
    /// </summary>
    [VerifyTest]
    public void CorrelationId_IsTheTraceparentsTraceIdWhenThePipelineSpanJoinsIt()
    {
        using var listener = Listening();

        var context = ContextWith(
            ("traceparent", Traceparent),
            (CorrelationHeaderFilter.HeaderName, "my-trace-123")
        );
        var logger = new RequestLogger(Pipeline.Logger<RequestLogger>());

        logger.RequestBegin(context);

        Assert.Equal(TraceparentTraceId, context.CorrelationId);

        logger.RequestEnd(context);
    }

    /// <summary>
    /// An activity nothing collects does not hide the caller's id. ASP.NET Core starts one for every
    /// request whenever logging is on.
    /// </summary>
    [VerifyTest]
    public void CorrelationId_IsTheCallersIdAheadOfAnUncollectedActivity()
    {
        using var ambient = new Activity("Microsoft.AspNetCore.Hosting.HttpRequestIn").Start();

        var context = ContextWith((CorrelationHeaderFilter.HeaderName, "my-trace-123"));

        Assert.Equal("my-trace-123", context.CorrelationId);
    }

    /// <summary>
    /// With no usable header, an uncollected activity's trace id is used rather than a minted id,
    /// because the host's own log lines already carry it.
    /// </summary>
    [VerifyTest]
    public void CorrelationId_IsAnUncollectedActivitysTraceIdWhenTheCallerSentNothing()
    {
        using var ambient = new Activity("Microsoft.AspNetCore.Hosting.HttpRequestIn").Start();

        var context = ContextWith((CorrelationHeaderFilter.HeaderName, "not well formed"));

        Assert.Equal(ambient.TraceId.ToHexString(), context.CorrelationId);
    }

    /// <summary>The caller's id is the one on every log line of the request.</summary>
    [VerifyTest]
    public void RequestBegin_PutsTheCallersCorrelationIdInScope()
    {
        var provider = new ScopeCapturingProvider();
        using var factory = LoggerFactory.Create(builder => builder.AddProvider(provider));

        var context = ContextWith((CorrelationHeaderFilter.HeaderName, "my-trace-123"));
        var logger = new RequestLogger(factory.CreateLogger<RequestLogger>());

        logger.RequestBegin(context);

        factory.CreateLogger("Application").LogInformation("charging card");

        logger.RequestEnd(context);

        Assert.Contains("my-trace-123", provider.ScopesFor("charging card"));
    }

    /// <summary>The caller gets its own id back.</summary>
    [VerifyTest]
    public async Task CorrelationHeaderFilter_EchoesTheCallersCorrelationId()
    {
        var context = ContextWith((CorrelationHeaderFilter.HeaderName, "my-trace-123"));

        await Pipeline.Chain(context, new CorrelationHeaderFilter()).Next();

        Assert.Equal(
            "my-trace-123",
            context.Response.Headers[CorrelationHeaderFilter.HeaderName].ToString()
        );
    }

    /// <summary>A malformed id never reaches the response.</summary>
    [VerifyTest]
    public async Task CorrelationHeaderFilter_ReplacesAMalformedCorrelationId()
    {
        const string malformed = "x\r\nSet-Cookie: session=stolen";

        var context = ContextWith((CorrelationHeaderFilter.HeaderName, malformed));

        await Pipeline.Chain(context, new CorrelationHeaderFilter()).Next();

        var echoed = context.Response.Headers[CorrelationHeaderFilter.HeaderName].ToString();

        Assert.NotEqual(malformed, echoed);
        AssertMinted(echoed);
    }

    // ----------------------------------------------------------- the generator

    /// <summary>
    /// Outside any activity the generator issues a fresh id rather than the all-zero trace id an
    /// absent activity would otherwise imply.
    /// </summary>
    [VerifyTest]
    public void ForCurrentTrace_DoesNotIssueTheZeroTraceId()
    {
        var zero = default(ActivityTraceId).ToHexString();

        Assert.NotEqual(zero, CorrelationIdentifier.ForCurrentTrace());
    }

    /// <summary>
    /// No duplicates within the process, whatever the thread. The generator hands each thread a
    /// block of the counter to spend locally, and a block handed to two threads at once is the one
    /// way this can go wrong, so it is worth taking enough ids to catch it.
    /// </summary>
    [VerifyTest]
    public void ForCurrentTrace_IssuesNoDuplicatesAcrossThreads()
    {
        const int threads = 8;
        const int each = 50_000;

        var issued = new string[threads][];

        Parallel.For(
            0,
            threads,
            thread =>
            {
                var mine = new string[each];

                for (var i = 0; i < each; i++)
                {
                    mine[i] = CorrelationIdentifier.ForCurrentTrace();
                }

                issued[thread] = mine;
            }
        );

        var all = issued.SelectMany(ids => ids).ToList();

        Assert.Equal(threads * each, all.Count);
        Assert.Equal(all.Count, all.Distinct().Count());
    }

    /// <summary>
    /// Ids issued on one thread ascend as text, because the counter ascends and the alphabet is in
    /// ASCII order. Two hundred of them crosses several block boundaries, which is where an
    /// off-by-one in the refill would show up as a repeat or a jump backwards.
    /// </summary>
    [VerifyTest]
    public void ForCurrentTrace_AscendsOnOneThread()
    {
        var issued = Enumerable
            .Range(0, 200)
            .Select(_ => CorrelationIdentifier.ForCurrentTrace())
            .ToList();

        Assert.Equal(issued.OrderBy(id => id, StringComparer.Ordinal), issued);
        Assert.Equal(issued.Count, issued.Distinct().Count());
    }

    /// <summary>Reads back the Unix millisecond the id leads with.</summary>
    private static long DecodeMillisecond(string id) =>
        id[..7].Aggregate(0L, (value, c) => (value << 6) | (uint)Base64Digits.IndexOf(c));

    /// <summary>Captures the scopes in force when each message was written.</summary>
    private sealed class ScopeCapturingProvider : ILoggerProvider
    {
        private readonly List<(string Message, List<string> Scopes)> _written = new();
        private readonly AsyncLocal<Stack<object>> _scopes = new();

        public IEnumerable<string> ScopesFor(string message) =>
            _written.Where(w => w.Message == message).SelectMany(w => w.Scopes);

        public ILogger CreateLogger(string categoryName) => new Capturing(this);

        public void Dispose() { }

        private Stack<object> Current => _scopes.Value ??= new Stack<object>();

        private sealed class Capturing : ILogger
        {
            private readonly ScopeCapturingProvider _provider;

            public Capturing(ScopeCapturingProvider provider)
            {
                _provider = provider;
            }

            public IDisposable? BeginScope<TState>(TState state)
                where TState : notnull
            {
                _provider.Current.Push(state);

                return new Pop(_provider);
            }

            public bool IsEnabled(LogLevel logLevel) => true;

            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter
            )
            {
                var scopes = _provider.Current.SelectMany(Values).ToList();

                _provider._written.Add((formatter(state, exception), scopes));
            }

            private static IEnumerable<string> Values(object scope) =>
                scope is IReadOnlyList<KeyValuePair<string, object>> pairs
                    ? pairs.Select(p => p.Value?.ToString() ?? "")
                    : new[] { scope.ToString() ?? "" };

            private sealed class Pop : IDisposable
            {
                private readonly ScopeCapturingProvider _provider;

                public Pop(ScopeCapturingProvider provider)
                {
                    _provider = provider;
                }

                public void Dispose()
                {
                    if (_provider.Current.Count > 0)
                    {
                        _provider.Current.Pop();
                    }
                }
            }
        }
    }
}
