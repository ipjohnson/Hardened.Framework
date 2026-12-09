using System.Runtime.CompilerServices;
using System.Text;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Headers;
using Hardened.Requests.Abstract.Logging;
using Hardened.Requests.Abstract.Metrics;
using Hardened.Requests.Abstract.Serializer;
using Hardened.Requests.Abstract.Timeouts;
using Hardened.Requests.Runtime.Errors;
using Hardened.Requests.Runtime.Execution;
using Hardened.Requests.Runtime.Filters;
using Hardened.Requests.Runtime.Tests.Support;
using Hardened.Requests.Runtime.Validation;
using Hardened.Shared.Runtime.Collections;
using Hardened.Shared.Runtime.Metrics;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using Xunit;

namespace Hardened.Requests.Runtime.Tests.Filters;

/// <summary>
/// Streaming responses. A handler returning <c>IAsyncEnumerable&lt;T&gt;</c> is serialized one
/// item per line as newline-delimited JSON rather than buffered into a single document, so a
/// caller can start reading before the handler has finished producing.
///
/// <para>
/// The shape of the output is the contract: one item per line, and a single newline when nothing
/// was produced.
/// </para>
/// <para>
/// Every request here states no preference unless a test is about <c>Accept</c>, which a stream
/// now reads the way an operation answering a model does.
/// </para>
/// </summary>
public class AsyncEnumerableIoFilterTests
{
    private static readonly Func<IExecutionContext, Task<IExecutionRequestParameters>> Empty = _ =>
        Task.FromResult(EmptyParameters.Instance);

    /// <summary>
    /// Stands in for the real serializer by writing the response value's text straight to the
    /// body, so the assertions are about the framing the filter adds rather than about JSON.
    /// </summary>
    private static Task WriteValue(IExecutionContext context)
    {
        var bytes = Encoding.UTF8.GetBytes(context.Response.ResponseValue?.ToString() ?? "");

        return context.Response.Body.WriteAsync(bytes, 0, bytes.Length);
    }

    private static AsyncEnumerableIoFilter<T> Filter<T>(
        Func<IExecutionContext, Task>? serialize = null,
        Action<IExecutionContext>? headerActions = null,
        IStreamFraming? framing = null,
        TimeSpan heartbeat = default,
        IMemoryStreamPool? streamPool = null
    ) => new(Empty, serialize ?? WriteValue, headerActions, framing, heartbeat, streamPool);

    private static IStreamFraming Framing(string name) =>
        name == "sse" ? SseFraming.Instance : NdjsonFraming.Instance;

    private static async IAsyncEnumerable<string> Items(params string[] values)
    {
        foreach (var value in values)
        {
            await Task.Yield();

            yield return value;
        }
    }

    private static string Body(IExecutionContext context) =>
        Encoding.UTF8.GetString(((MemoryStream)context.Response.Body).ToArray());

    [VerifyTest]
    public async Task EachStreamedItemIsWrittenOnItsOwnLine()
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = Items("alpha", "beta", "gamma");

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Equal("alpha\nbeta\ngamma\n", Body(context));
    }

    [VerifyTest]
    public async Task AStreamedResponseIsMarkedAsNewlineDelimitedJson()
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = Items("only");

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Equal("application/x-ndjson", context.Response.ContentType);
    }

    /// <summary>
    /// The filter serializes the stream itself, so it clears <c>ShouldSerialize</c>: a
    /// transport that serialized again afterwards would append the enumerable's
    /// <c>ToString</c> to the body it had just streamed.
    /// </summary>
    [VerifyTest]
    public async Task StreamingClearsShouldSerializeSoNothingSerializesTheStreamAgain()
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = Items("one");

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.False(context.Response.ShouldSerialize);
    }

    /// <summary>
    /// A trailing newline is written even for an empty stream, so the body is never
    /// zero-length. Lambda Function URLs do not close the body stream promptly for a
    /// zero-byte response and downstream readers hang waiting for it.
    /// </summary>
    [VerifyTest]
    public async Task AnEmptyStreamStillWritesATrailingNewlineSoTheBodyIsNeverEmpty()
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = Items();

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Equal("\n", Body(context));
    }

    /// <summary>
    /// A handler on a streaming route that returns something other than the stream falls back
    /// to ordinary serialization rather than producing nothing.
    /// </summary>
    [VerifyTest]
    public async Task ANonStreamingResponseValueIsSerializedNormally()
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = "not-a-stream";

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Equal("not-a-stream", Body(context));
        Assert.NotEqual("application/x-ndjson", context.Response.ContentType);
    }

    /// <summary>
    /// A stream of the wrong item type is not the stream this filter is generic over, so it
    /// takes the ordinary serialization path rather than streaming items of a type the route
    /// never declared.
    /// </summary>
    [VerifyTest]
    public async Task AStreamOfADifferentItemTypeIsNotStreamed()
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<int>(),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = Items("alpha");

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.NotEqual("application/x-ndjson", context.Response.ContentType);
        Assert.DoesNotContain("alpha\n", Body(context));
    }

    /// <summary>
    /// An exception takes precedence over the stream: the error is serialized and no items are
    /// written, so a caller never sees a half-streamed body followed by an error document.
    /// </summary>
    [VerifyTest]
    public async Task AnExceptionIsSerializedInsteadOfTheStream()
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = Items("never-written");

                    throw new InvalidOperationException("handler failed");
                })
            )
            .Next();

        Assert.IsType<InvalidOperationException>(context.Response.ExceptionValue);
        Assert.DoesNotContain("never-written", Body(context));
    }

    /// <summary>
    /// A binding failure is recorded and reported the same way it is for a non-streaming
    /// route, and the handler does not run.
    /// </summary>
    [VerifyTest]
    public async Task AFailureBindingParametersSkipsTheStreamEntirely()
    {
        var logger = Substitute.For<IRequestLogger>();
        var handlerRan = false;

        var context = Pipeline.Context(configureServices: services =>
            services.AddSingleton(logger)
        );

        var failure = new FormatException("bad page size");

        var filter = new AsyncEnumerableIoFilter<string>(
            _ => Task.FromException<IExecutionRequestParameters>(failure),
            WriteValue,
            null
        );

        await Pipeline
            .Chain(
                context,
                filter,
                new Pipeline.Inline(_ =>
                {
                    handlerRan = true;

                    return Task.CompletedTask;
                })
            )
            .Next();

        var recorded = Assert.IsType<BadRequestException>(context.Response.ExceptionValue);

        Assert.Same(failure, recorded.InnerException);
        Assert.False(handlerRan);

        logger.Received(1).RequestParameterBindFailed(context, failure);
    }

    /// <summary>
    /// A parameter that would not bind is reported with the constraint failures of the ones that
    /// did, as on a non-streaming route.
    /// </summary>
    [VerifyTest]
    public async Task ABindingFailureCarriesTheConstraintsOfWhatBound()
    {
        var context = Pipeline.Context(configureServices: services =>
            services.AddSingleton(Substitute.For<IRequestLogger>())
        );

        var failures = new ParameterBindingFailures();

        failures.Add(
            new ValidationException(
                ValidationModules.ValidationResult.FromErrors(
                    new[] { new ValidationModules.ValidationError("status", "invalid", "status") }
                )
            )
        );

        var filter = new AsyncEnumerableIoFilter<string>(
            _ =>
            {
                failures.ThrowIfAny(new ValidationFilterTests.Payload());

                return Task.FromResult<IExecutionRequestParameters>(
                    new ValidationFilterTests.Payload()
                );
            },
            WriteValue,
            null
        );

        var constraints = new ValidationFilter<ValidationFilterTests.Payload>(
            new[] { ValidationFilterTests.SecondPayloadValidator.Instance }
        );

        ((IBindingFilter)filter).ConstraintFilters = new Func<IExecutionContext, IExecutionFilter>[]
        {
            _ => constraints,
        };

        await Pipeline.Chain(context, filter).Next();

        var recorded = Assert.IsType<ParameterBindingException>(context.Response.ExceptionValue);

        Assert.Equal(
            new[] { "status", "second" },
            recorded.ValidationResult.Errors.Select(error => error.Field)
        );
    }

    /// <summary>
    /// A request that something ahead of this filter already refused does not have its body read.
    ///
    /// <para>
    /// This is the streaming route's half of the rule <c>IoFilter</c> follows. A requirement over
    /// grants alone is settled before serialization so that a request presenting no credential
    /// never costs a large deserialization before it is rejected; binding here would hand that
    /// position back for the routes most likely to be carrying a large body.
    /// </para>
    /// </summary>
    [VerifyTest]
    public async Task ARequestAlreadyRefusedIsNeitherBoundNorStreamed()
    {
        var log = new List<string>();
        var context = Pipeline.Context(accept: null);
        var bound = false;

        context.Response.ExceptionValue = new InvalidOperationException("refused upstream");

        var filter = new AsyncEnumerableIoFilter<string>(
            _ =>
            {
                bound = true;

                return Task.FromResult(EmptyParameters.Instance);
            },
            _ =>
            {
                log.Add("serialize");

                return Task.CompletedTask;
            },
            null
        );

        await Pipeline
            .Chain(
                context,
                filter,
                new Pipeline.Inline(c =>
                {
                    log.Add("handler");

                    c.Context.Response.ResponseValue = Items("never-written");

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.False(bound);
        Assert.DoesNotContain("handler", log);

        // Still serialized, so the refusal reaches the caller rather than dying in the pipeline.
        Assert.Contains("serialize", log);
    }

    /// <summary>
    /// A bind that never happened is not measured. Recording the duration anyway would put a
    /// near-zero on the histogram for every refused request, which reads as a very fast
    /// deserialization rather than as none - and refused requests are exactly the population you
    /// would go to that histogram to explain.
    /// </summary>
    [VerifyTest]
    public async Task ARequestAlreadyRefusedRecordsNoBindDuration()
    {
        var metrics = Substitute.For<IMetricLogger>();
        var context = Pipeline.Context(metrics: metrics);

        context.Response.ExceptionValue = new InvalidOperationException("refused upstream");

        await Pipeline.Chain(context, Filter<string>()).Next();

        metrics.DidNotReceive().Record(RequestMetrics.ParameterBindDuration, Arg.Any<double>());
    }

    /// <summary>
    /// Configured response headers apply to a streamed response too, and must be applied
    /// before the first item goes out.
    /// </summary>
    [VerifyTest]
    public async Task ConfiguredHeaderActionsApplyToAStreamedResponse()
    {
        var context = Pipeline.Context(accept: null);

        var filter = Filter<string>(headerActions: c => c.Response.Headers["X-Stream"] = "yes");

        await Pipeline
            .Chain(
                context,
                filter,
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = Items("item");

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Equal("yes", context.Response.Headers["X-Stream"].ToString());
        Assert.Equal("item\n", Body(context));
    }

    #region a 204 ends a subscription

    /// <summary>
    /// A handler that has nothing more to say sets 204 from inside its iterator and yields nothing,
    /// and nothing is written: no content type, no completion bytes. Kestrel aborts the connection
    /// on a 204 with a body, and a client reads that as a network error and reconnects - the
    /// opposite of what a 204 is for. Decided in the filter rather than the framing because it
    /// holds for both.
    /// </summary>
    [VerifyTest]
    [Row("sse")]
    [Row("ndjson")]
    public async Task A204FromTheHandlerWritesNoFramingAndNoCompletion(string framing)
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(framing: Framing(framing)),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = EndsSubscription(c.Context);

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Equal(204, context.Response.Status);
        Assert.Null(context.Response.ContentType);
        Assert.Equal("", Body(context));
        Assert.False(context.Response.ShouldSerialize);
    }

    private static async IAsyncEnumerable<string> EndsSubscription(IExecutionContext context)
    {
        await Task.Yield();

        context.Response.Status = 204;

        yield break;
    }

    #endregion

    #region failures

    /// <summary>
    /// A failure before the first item is an error document under its own status, the same as a
    /// failure in the handler call: the iterator has begun, but nothing has reached the wire, so
    /// there is still a whole response to answer with.
    /// </summary>
    [VerifyTest]
    public async Task AFailureBeforeTheFirstItemIsAnErrorDocumentNotAStream()
    {
        var serialized = new List<string>();
        var context = Pipeline.Context(accept: null);

        var filter = new AsyncEnumerableIoFilter<string>(
            Empty,
            c =>
            {
                serialized.Add(c.Response.ExceptionValue?.Message ?? "no failure");

                return Task.CompletedTask;
            },
            null,
            SseFraming.Instance
        );

        await Pipeline
            .Chain(
                context,
                filter,
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = FailsBeforeFirst();

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Equal("before the first item", Assert.Single(serialized));
        Assert.Null(context.Response.ContentType);
        Assert.Equal("", Body(context));
        Assert.False(context.Response.ShouldSerialize);
    }

    /// <summary>
    /// A failure after the first item ends the stream and reaches the host, because the bytes are
    /// with the client and nothing can take them back. On Kestrel that is a connection abort; to a
    /// client it is the connection ending, which it reconnects from with <c>Last-Event-ID</c>.
    /// </summary>
    [VerifyTest]
    public async Task AFailureAfterTheFirstItemEndsTheStream()
    {
        var context = Pipeline.Context(accept: null);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Pipeline
                .Chain(
                    context,
                    Filter<string>(framing: SseFraming.Instance),
                    new Pipeline.Inline(c =>
                    {
                        c.Context.Response.ResponseValue = FailsAfterFirst();

                        return Task.CompletedTask;
                    })
                )
                .Next()
        );

        Assert.Equal("data: alpha\n\n", Body(context));
        Assert.Equal(KnownContentType.EventStream, context.Response.ContentType);
    }

    /// <summary>
    /// A request naming only types this stream is not is answered 406 before the first item, as a
    /// JSON operation answers <c>Accept: text/csv</c>. The body names the stream's media type.
    /// </summary>
    [VerifyTest]
    public async Task ARequestThatWillNotTakeTheStreamIs406()
    {
        var serialized = new List<Exception?>();
        var context = Pipeline.Context(accept: "application/json");
        var enumerated = false;

        var filter = new AsyncEnumerableIoFilter<string>(
            Empty,
            c =>
            {
                serialized.Add(c.Response.ExceptionValue);

                return Task.CompletedTask;
            },
            null,
            SseFraming.Instance
        );

        await Pipeline.Chain(context, filter, Handler(Tracked(() => enumerated = true))).Next();

        var refused = Assert.IsType<NotAcceptableException>(Assert.Single(serialized));

        Assert.Equal("This operation produces text/event-stream.", refused.Message);
        Assert.False(enumerated);
        Assert.Null(context.Response.ContentType);
        Assert.Equal("", Body(context));
    }

    [VerifyTest]
    [Row(null)]
    [Row("*/*")]
    [Row("text/*")]
    [Row("text/event-stream")]
    [Row("application/json, text/event-stream")]
    public async Task ARequestThatTakesTheStreamGetsIt(string? accept)
    {
        var context = Pipeline.Context(accept: accept);

        await Pipeline
            .Chain(context, Filter<string>(framing: SseFraming.Instance), Handler(Items("alpha")))
            .Next();

        Assert.Equal("data: alpha\n\n", Body(context));
    }

    /// <summary>
    /// Under the lenient mode a stream is sent whatever <c>Accept</c> says, as an operation with one
    /// declared type is.
    /// </summary>
    [VerifyTest]
    public async Task UnderLenientNegotiationTheStreamIsSentAnyway()
    {
        var context = Pipeline.Context(
            accept: "application/json",
            configureServices: services =>
                services.AddSingleton<IContentNegotiationPolicy>(
                    new ContentNegotiationPolicy(ContentNegotiationMode.Lenient)
                )
        );

        await Pipeline
            .Chain(context, Filter<string>(framing: SseFraming.Instance), Handler(Items("alpha")))
            .Next();

        Assert.Equal("data: alpha\n\n", Body(context));
    }

    private static async IAsyncEnumerable<string> Tracked(Action onStart)
    {
        onStart();

        await Task.Yield();

        yield return "alpha";
    }

    /// <summary>
    /// A budget that runs out before the first item is answered with the deadline's status, as it
    /// is for a handler that does not stream: nothing has reached the wire, so there is still a
    /// whole response to send. It used to end the request with a 500 and no body.
    /// </summary>
    [VerifyTest]
    public async Task ABoundedStreamCancelledBeforeItsFirstItemIsAnErrorDocument()
    {
        using var cancellation = new CancellationTokenSource();
        var serialized = new List<Exception?>();
        var context = Pipeline.Cancellable(cancellation.Token, accept: null);

        context.HandlerInfo = new ExecutionRequestHandlerInfo(
            "/feed",
            "GET",
            typeof(AsyncEnumerableIoFilterTests),
            "Feed",
            timeout: new TimeoutPolicy(100)
        );

        var filter = new AsyncEnumerableIoFilter<string>(
            Empty,
            c =>
            {
                serialized.Add(c.Response.ExceptionValue);

                return Task.CompletedTask;
            },
            null,
            SseFraming.Instance
        );

        cancellation.Cancel();

        await Pipeline.Chain(context, filter, Handler(WaitsForever(cancellation.Token))).Next();

        Assert.IsAssignableFrom<OperationCanceledException>(Assert.Single(serialized));
        Assert.Null(context.Response.ContentType);
        Assert.Equal("", Body(context));
    }

    /// <summary>
    /// With no budget, a cancelled request is a caller who hung up, and nobody is there to read an
    /// error document.
    /// </summary>
    [VerifyTest]
    public async Task AnUnboundedStreamCancelledBeforeItsFirstItemIsNotAnswered()
    {
        using var cancellation = new CancellationTokenSource();
        var serialized = 0;
        var context = Pipeline.Cancellable(cancellation.Token, accept: null);

        var filter = new AsyncEnumerableIoFilter<string>(
            Empty,
            _ =>
            {
                serialized++;

                return Task.CompletedTask;
            },
            null,
            SseFraming.Instance
        );

        cancellation.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            Pipeline.Chain(context, filter, Handler(WaitsForever(cancellation.Token))).Next()
        );

        Assert.Equal(0, serialized);
    }

    private static async IAsyncEnumerable<string> WaitsForever(
        [EnumeratorCancellation] CancellationToken cancellationToken = default
    )
    {
        await Task.Delay(Timeout.Infinite, cancellationToken);

        yield return "never";
    }

    private static async IAsyncEnumerable<string> FailsBeforeFirst()
    {
        await Task.Yield();

        if (Throw("before the first item"))
        {
            yield return "never";
        }
    }

    private static async IAsyncEnumerable<string> FailsAfterFirst()
    {
        yield return "alpha";

        await Task.Yield();

        if (Throw("after the first item"))
        {
            yield return "never";
        }
    }

    private static bool Throw(string message) => throw new InvalidOperationException(message);

    #endregion

    #region one write per item

    private static IExecutionFilter Handler(IAsyncEnumerable<string> stream) =>
        new Pipeline.Inline(c =>
        {
            c.Context.Response.ResponseValue = stream;

            return Task.CompletedTask;
        });

    /// <summary>
    /// Kestrel sends each write to a chunked response as a chunk of its own. Written straight
    /// through, an event was three: <c>data: </c>, the payload and the blank line, so an 89-event
    /// response left as 267 chunks where ASP.NET Core's sends 89.
    /// </summary>
    [VerifyTest]
    [Row("sse", "data: alpha\n\n|data: beta\n\n")]
    [Row("ndjson", "alpha\n|beta\n")]
    public async Task EachItemReachesTheTransportAsOneWrite(string framing, string expected)
    {
        var transport = new RecordingTransport();
        var context = Pipeline.Context(accept: null);

        context.Response.Body = transport;

        await Pipeline
            .Chain(
                context,
                Filter<string>(framing: Framing(framing)),
                Handler(Items("alpha", "beta"))
            )
            .Next();

        Assert.Equal(expected.Split('|'), transport.Writes);
    }

    [VerifyTest]
    public async Task EveryPooledStreamIsReturnedWhenTheStreamEnds()
    {
        var pool = new CountingStreamPool();
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(framing: SseFraming.Instance, streamPool: pool),
                Handler(Items("alpha", "beta", "gamma"))
            )
            .Next();

        Assert.Equal(3, pool.Lent);
        Assert.Equal(0, pool.Outstanding);
        Assert.True(pool.NoneWrittenAfterReturn);
    }

    /// <summary>
    /// An event stream can be quiet for hours. The stream an item was written into goes back before
    /// the filter waits for the next one, so a quiet connection holds nothing from the pool.
    /// </summary>
    [VerifyTest]
    public async Task NothingIsHeldFromThePoolWhileTheHandlerIsQuiet(
        CancellationToken cancellationToken
    )
    {
        var pool = new CountingStreamPool();
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = Pipeline.Context(accept: null);

        var run = Pipeline
            .Chain(
                context,
                Filter<string>(framing: SseFraming.Instance, streamPool: pool),
                Handler(OneThenQuiet(waiting, release.Task))
            )
            .Next();

        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

        Assert.Equal(1, pool.Lent);
        Assert.Equal(0, pool.Outstanding);

        release.SetResult();

        await run;

        Assert.Equal("data: alpha\n\ndata: beta\n\n", Body(context));
        Assert.Equal(0, pool.Outstanding);
    }

    private static async IAsyncEnumerable<string> OneThenQuiet(
        TaskCompletionSource waiting,
        Task release
    )
    {
        yield return "alpha";

        waiting.SetResult();

        await release;

        yield return "beta";
    }

    [VerifyTest]
    public async Task APooledStreamIsReturnedWhenTheHandlerFailsAfterTheFirstItem()
    {
        var pool = new CountingStreamPool();
        var context = Pipeline.Context(accept: null);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Pipeline
                .Chain(
                    context,
                    Filter<string>(framing: SseFraming.Instance, streamPool: pool),
                    Handler(FailsAfterFirst())
                )
                .Next()
        );

        Assert.Equal(0, pool.Outstanding);
    }

    [VerifyTest]
    public async Task APooledStreamIsReturnedWhenTheTransportFails()
    {
        var pool = new CountingStreamPool();
        var context = Pipeline.Context(accept: null);

        context.Response.Body = new RecordingTransport { FailOnWrite = 2 };

        await Assert.ThrowsAsync<IOException>(() =>
            Pipeline
                .Chain(
                    context,
                    Filter<string>(framing: SseFraming.Instance, streamPool: pool),
                    Handler(Items("alpha", "beta"))
                )
                .Next()
        );

        Assert.Equal(2, pool.Lent);
        Assert.Equal(0, pool.Outstanding);
    }

    /// <summary>
    /// The transport is back on the response once the stream ends, including when it failed before
    /// its first byte, so the error document goes to the transport rather than into a buffer.
    /// </summary>
    [VerifyTest]
    public async Task TheTransportIsBackOnTheResponseAfterTheStream(
        CancellationToken cancellationToken
    )
    {
        var transport = new RecordingTransport();
        var context = Pipeline.Context(accept: null);

        context.Response.Body = transport;

        var filter = Filter<string>(
            serialize: c =>
            {
                var message = Encoding.UTF8.GetBytes(c.Response.ExceptionValue?.Message ?? "");

                return c.Response.Body.WriteAsync(message, 0, message.Length, cancellationToken);
            },
            framing: SseFraming.Instance
        );

        await Pipeline.Chain(context, filter, Handler(FailsBeforeFirst())).Next();

        Assert.Same(transport, context.Response.Body);
        Assert.Equal("before the first item", Assert.Single(transport.Writes));
    }

    /// <summary>
    /// A compressing transport decides at its first write whether to compress, and declines once
    /// <c>ResponseStarted</c> is true. The testing host answers that from the body's position, as
    /// the Lambda and Azure Functions hosts do, so the response has to read as unstarted while the
    /// first item is handed over.
    /// </summary>
    [VerifyTest]
    public async Task ATransportThatDecidesAtItsFirstWriteSeesAnUnstartedResponse()
    {
        bool? startedAtFirstWrite = null;
        var context = Pipeline.Context(accept: null);

        context.Response.Body = new RecordingTransport
        {
            OnWrite = () => startedAtFirstWrite ??= context.Response.ResponseStarted,
        };

        await Pipeline
            .Chain(context, Filter<string>(framing: SseFraming.Instance), Handler(Items("alpha")))
            .Next();

        Assert.False(startedAtFirstWrite);
    }

    #endregion

    #region heartbeats

    /// <summary>
    /// A body that says when the heartbeat has been written, so the test can hold the handler
    /// quiet until then and release it afterwards, with no clock and no guessed sleep.
    /// </summary>
    private sealed class WatchedBody : MemoryStream
    {
        private readonly TaskCompletionSource _heartbeatSeen;

        public WatchedBody(TaskCompletionSource heartbeatSeen)
        {
            _heartbeatSeen = heartbeatSeen;
        }

        public override void Write(byte[] buffer, int offset, int count)
        {
            base.Write(buffer, offset, count);

            if (Encoding.UTF8.GetString(ToArray()).Contains(": keep-alive\n\n"))
            {
                _heartbeatSeen.TrySetResult();
            }
        }
    }

    private static async IAsyncEnumerable<string> Gated(Task release, string value)
    {
        await release;

        yield return value;
    }

    private static async IAsyncEnumerable<string> QuietThen(TimeSpan quiet, params string[] values)
    {
        await Task.Delay(quiet, VerificationGlue.Tests.TestContext.Current!.CancellationToken);

        foreach (var value in values)
        {
            yield return value;
        }
    }

    /// <summary>
    /// A handler that is quiet for longer than the interval gets a heartbeat, and the item that
    /// eventually arrives follows it. The handler is released only once the heartbeat has been
    /// observed on the body, so the order is asserted rather than hoped for.
    /// </summary>
    [VerifyTest]
    public async Task AQuietStreamGetsAHeartbeat(CancellationToken cancellationToken)
    {
        var heartbeatSeen = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously
        );
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var context = Pipeline.Context(accept: null);

        context.Response.Body = new WatchedBody(heartbeatSeen);

        var run = Pipeline
            .Chain(
                context,
                Filter<string>(
                    framing: SseFraming.Instance,
                    heartbeat: TimeSpan.FromMilliseconds(10)
                ),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = Gated(release.Task, "alpha");

                    return Task.CompletedTask;
                })
            )
            .Next();

        await heartbeatSeen.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

        release.SetResult();

        await run;

        var body = Body(context);

        Assert.StartsWith(": keep-alive\n\n", body);
        Assert.EndsWith("data: alpha\n\n", body);
        Assert.DoesNotContain(":\n\n", body);
    }

    [VerifyTest]
    public async Task AStreamThatYieldsPromptlyGetsNoHeartbeat()
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(framing: SseFraming.Instance, heartbeat: TimeSpan.FromSeconds(1)),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = Items("alpha", "beta");

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Equal("data: alpha\n\ndata: beta\n\n", Body(context));
    }

    [VerifyTest]
    public async Task AZeroIntervalMeansNoHeartbeat()
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(framing: SseFraming.Instance),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = QuietThen(
                        TimeSpan.FromMilliseconds(100),
                        "alpha"
                    );

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Equal("data: alpha\n\n", Body(context));
    }

    /// <summary>
    /// The format has no comment syntax, so the framing declines and the filter stops asking.
    /// </summary>
    [VerifyTest]
    public async Task NdjsonGetsNoHeartbeatWhateverTheInterval()
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(heartbeat: TimeSpan.FromMilliseconds(10)),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = QuietThen(
                        TimeSpan.FromMilliseconds(100),
                        "alpha"
                    );

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Equal("alpha\n", Body(context));
    }

    /// <summary>
    /// A heartbeat is bytes, and the empty-stream comment exists only to put a byte on a body that
    /// has none. A stream that heartbeated and then ended without events writes no second comment.
    /// </summary>
    [VerifyTest]
    public async Task AnEmptyStreamThatHeartbeatedWritesNoCompletionComment()
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(
                    framing: SseFraming.Instance,
                    heartbeat: TimeSpan.FromMilliseconds(10)
                ),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = QuietThen(TimeSpan.FromMilliseconds(100));

                    return Task.CompletedTask;
                })
            )
            .Next();

        var body = Body(context);

        Assert.Contains(": keep-alive\n\n", body);
        Assert.DoesNotContain(":\n\n", body);
    }

    #endregion

    #region event-stream headers

    [VerifyTest]
    public async Task AnEventStreamCarriesNoCacheAndNoAccelBuffering()
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(framing: SseFraming.Instance),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = Items("alpha");

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Equal("no-cache", context.Response.Headers[KnownHeaders.CacheControl].ToString());
        Assert.Equal("no", context.Response.Headers[KnownHeaders.XAccelBuffering].ToString());
    }

    /// <summary>A handler or filter that already said something about caching is not overruled.</summary>
    [VerifyTest]
    public async Task AHandlersOwnCacheControlIsKeptOnAnEventStream()
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(framing: SseFraming.Instance),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.Headers[KnownHeaders.CacheControl] = "no-store";
                    c.Context.Response.ResponseValue = Items("alpha");

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Equal("no-store", context.Response.Headers[KnownHeaders.CacheControl].ToString());
    }

    /// <summary>
    /// A newline-delimited response is an ordinary representation a cache may keep, so it is left
    /// to say for itself.
    /// </summary>
    [VerifyTest]
    public async Task ANewlineDelimitedStreamCarriesNeitherHeader()
    {
        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                Filter<string>(),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = Items("alpha");

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.False(context.Response.Headers.ContainsKey(KnownHeaders.CacheControl));
        Assert.False(context.Response.Headers.ContainsKey(KnownHeaders.XAccelBuffering));
    }

    #endregion

    #region a body that refuses synchronous writes

    private static string Rejecting(IExecutionContext context) =>
        Encoding.UTF8.GetString(((SynchronousWritesRejectedStream)context.Response.Body).ToArray());

    /// <summary>
    /// Every byte a framing writes goes through <c>WriteAsync</c>. The transport behind a real host
    /// refuses a synchronous write, and a framing that wrote its prefix that way answered 500 on
    /// every event stream while passing every test here over a <c>MemoryStream</c>.
    /// </summary>
    [VerifyTest]
    [Row("sse", "id: 1\ndata: alpha\n\ndata: beta\n\n")]
    [Row("ndjson", "alpha\nbeta\n")]
    public async Task AFramingWritesNothingSynchronously(string framing, string expected)
    {
        var context = Pipeline.Context(accept: null);

        context.Response.Body = new SynchronousWritesRejectedStream();

        await Pipeline
            .Chain(
                context,
                Filter<object>(framing: Framing(framing)),
                new Pipeline.Inline(c =>
                {
                    // An event with an id for the SSE framing, so the field line is written too;
                    // plain items for NDJSON, which frames whatever it is handed as it is.
                    c.Context.Response.ResponseValue =
                        framing == "sse" ? Events() : Items("alpha", "beta");

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Null(context.Response.ExceptionValue);
        Assert.Equal(expected, Rejecting(context));
    }

    /// <summary>The completion of an empty stream is a write too, in both framings.</summary>
    [VerifyTest]
    [Row("sse", ":\n\n")]
    [Row("ndjson", "\n")]
    public async Task AnEmptyStreamsCompletionIsWrittenAsynchronously(
        string framing,
        string expected
    )
    {
        var context = Pipeline.Context(accept: null);

        context.Response.Body = new SynchronousWritesRejectedStream();

        await Pipeline
            .Chain(
                context,
                Filter<string>(framing: Framing(framing)),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = Items();

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Null(context.Response.ExceptionValue);
        Assert.Equal(expected, Rejecting(context));
    }

    /// <summary>And so is the heartbeat, which #262 added synchronously beside the others.</summary>
    [VerifyTest]
    public async Task AHeartbeatIsWrittenAsynchronously()
    {
        var context = Pipeline.Context(accept: null);

        context.Response.Body = new SynchronousWritesRejectedStream();

        await Pipeline
            .Chain(
                context,
                Filter<string>(
                    framing: SseFraming.Instance,
                    heartbeat: TimeSpan.FromMilliseconds(10)
                ),
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = Slowly("late");

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Null(context.Response.ExceptionValue);
        Assert.Contains(": keep-alive\n\n", Rejecting(context));
        Assert.EndsWith("data: late\n\n", Rejecting(context));
    }

    /// <summary>One event carrying an id, one bare, so both the field and the data lines are covered.</summary>
    private static async IAsyncEnumerable<object> Events()
    {
        yield return new SseItem<string>("alpha", Id: "1");

        await Task.Yield();

        yield return "beta";
    }

    private static async IAsyncEnumerable<string> Slowly(string value)
    {
        await Task.Delay(100);

        yield return value;
    }

    #endregion
}
