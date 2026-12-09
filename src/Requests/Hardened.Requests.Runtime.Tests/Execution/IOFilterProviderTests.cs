using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Serializer;
using Hardened.Requests.Runtime.Configuration;
using Hardened.Requests.Runtime.Execution;
using Hardened.Requests.Runtime.Filters;
using Hardened.Requests.Runtime.Serializer;
using Hardened.Requests.Runtime.Streaming;
using Hardened.Requests.Runtime.Tests.Support;
using Hardened.Shared.Runtime.Collections;
using Microsoft.Extensions.Options;
using Microsoft.Extensions.Primitives;
using NSubstitute;
using Xunit;

namespace Hardened.Requests.Runtime.Tests.Execution;

/// <summary>
/// What builds the filter that reads a request body and writes a response.
/// </summary>
/// <remarks>
/// <para>
/// The provider was at 31% line / 25% branch, and the untaken branches are all in
/// <c>SetupHeaderActions</c> — which collapses four configurations into one delegate, or none.
/// Only the "nothing configured" shape was ever exercised, so the composition every application
/// setting a security header depends on was never run.
/// </para>
/// <para>
/// Asserted through a real filter rather than by reflecting on the returned delegate: the
/// observable behaviour is which headers are on the response after the filter has run, and the
/// collapsing is an optimisation underneath that.
/// </para>
/// </remarks>
public class IOFilterProviderTests
{
    private static IOFilterProvider Provider(
        Action<ResponseHeaderConfiguration>? configure = null,
        TimeSpan? heartbeatInterval = null,
        IMemoryStreamPool? streamPool = null
    )
    {
        var configuration = new ResponseHeaderConfiguration();

        configure?.Invoke(configuration);

        var serialization = Substitute.For<IContextSerializationService>();

        serialization.SerializeResponse(Arg.Any<IExecutionContext>()).Returns(Task.CompletedTask);
        serialization
            .SerializeResponse(
                Arg.Any<IExecutionContext>(),
                Arg.Any<IResponseSerializer?>(),
                Arg.Any<string?>()
            )
            .Returns(Task.CompletedTask);

        var streaming = new StreamingConfiguration();

        if (heartbeatInterval != null)
        {
            streaming.HeartbeatInterval = heartbeatInterval.Value;
        }

        return new IOFilterProvider(
            serialization,
            Options.Create<IResponseHeaderConfiguration>(configuration),
            Options.Create<IStreamingConfiguration>(streaming),
            memoryStreamPool: streamPool
        );
    }

    /// <summary>
    /// The configured interval reaches the streamed filter. Asserted through a stream that is quiet
    /// for longer than it, because the interval is otherwise invisible from outside.
    /// </summary>
    [VerifyTest]
    public async Task TheConfiguredHeartbeatIntervalReachesTheStreamedFilter()
    {
        var filter = Provider(heartbeatInterval: TimeSpan.FromMilliseconds(10))
            .ProvideAsyncEnumerableFilter<string>(HandlerInfo(), NoParameters, SseFraming.Instance);

        var context = Pipeline.Context(accept: null);

        await Pipeline
            .Chain(
                context,
                filter,
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = QuietThenOne();

                    return Task.CompletedTask;
                })
            )
            .Next();

        var body = System.Text.Encoding.UTF8.GetString(
            ((MemoryStream)context.Response.Body).ToArray()
        );

        Assert.Contains(": keep-alive\n\n", body);
    }

    /// <summary>
    /// The application's pool reaches the streamed filter, so the buffers items are written into
    /// come from the pool the rest of the pipeline shares.
    /// </summary>
    [VerifyTest]
    public async Task TheStreamPoolReachesTheStreamedFilter()
    {
        var pool = new CountingStreamPool();
        var filter = Provider(streamPool: pool)
            .ProvideAsyncEnumerableFilter<string>(HandlerInfo(), NoParameters, SseFraming.Instance);

        await Pipeline
            .Chain(
                Pipeline.Context(accept: null),
                filter,
                new Pipeline.Inline(c =>
                {
                    c.Context.Response.ResponseValue = TwoItems();

                    return Task.CompletedTask;
                })
            )
            .Next();

        Assert.Equal(2, pool.Lent);
        Assert.Equal(0, pool.Outstanding);
    }

    private static async IAsyncEnumerable<string> TwoItems()
    {
        yield return "one";

        await Task.Yield();

        yield return "two";
    }

    private static async IAsyncEnumerable<string> QuietThenOne()
    {
        await Task.Delay(100, VerificationGlue.Tests.TestContext.Current!.CancellationToken);

        yield return "one";
    }

    private static IExecutionRequestHandlerInfo HandlerInfo() =>
        Substitute.For<IExecutionRequestHandlerInfo>();

    private static Task<IExecutionRequestParameters> NoParameters(IExecutionContext _) =>
        Task.FromResult<IExecutionRequestParameters>(EmptyParameters.Instance);

    /// <summary>Runs the provided filter over a real context and hands back that context.</summary>
    private static async Task<IExecutionContext> Run(IExecutionFilter filter)
    {
        var context = Pipeline.Context();

        await Pipeline.Chain(context, filter).Next();

        return context;
    }

    [VerifyTest]
    public async Task NoConfiguredHeadersLeavesTheResponseHeadersAlone()
    {
        var context = await Run(Provider().ProvideFilter(HandlerInfo(), NoParameters));

        Assert.Empty(context.Response.Headers);
    }

    [VerifyTest]
    public async Task ACommonHeaderReachesTheResponse()
    {
        var filter = Provider(configuration => configuration.Add("X-Frame-Options", "DENY"))
            .ProvideFilter(HandlerInfo(), NoParameters);

        var context = await Run(filter);

        Assert.Equal("DENY", context.Response.Headers["X-Frame-Options"].ToString());
    }

    [VerifyTest]
    public async Task EveryCommonHeaderReachesTheResponse()
    {
        var filter = Provider(configuration =>
            {
                configuration.Add("X-Frame-Options", "DENY");
                configuration.Add("X-Content-Type-Options", "nosniff");
            })
            .ProvideFilter(HandlerInfo(), NoParameters);

        var context = await Run(filter);

        Assert.Equal("DENY", context.Response.Headers["X-Frame-Options"].ToString());
        Assert.Equal("nosniff", context.Response.Headers["X-Content-Type-Options"].ToString());
    }

    [VerifyTest]
    public async Task AConfiguredActionRunsAgainstTheResponse()
    {
        var filter = Provider(configuration =>
                configuration.Add(context => context.Response.Headers["X-Trace"] = "on")
            )
            .ProvideFilter(HandlerInfo(), NoParameters);

        var context = await Run(filter);

        Assert.Equal("on", context.Response.Headers["X-Trace"].ToString());
    }

    /// <summary>
    /// A single action is returned unwrapped rather than inside a loop. Behaviourally identical,
    /// which is the point — the optimisation must not change what runs.
    /// </summary>
    [VerifyTest]
    public async Task ASingleActionRunsExactlyOnce()
    {
        var calls = 0;

        var filter = Provider(configuration => configuration.Add(_ => calls++))
            .ProvideFilter(HandlerInfo(), NoParameters);

        await Run(filter);

        Assert.Equal(1, calls);
    }

    [VerifyTest]
    public async Task SeveralActionsAllRunInOrder()
    {
        var log = new List<string>();

        var filter = Provider(configuration =>
            {
                configuration.Add(_ => log.Add("first"));
                configuration.Add(_ => log.Add("second"));
            })
            .ProvideFilter(HandlerInfo(), NoParameters);

        await Run(filter);

        Assert.Equal(["first", "second"], log);
    }

    /// <summary>
    /// Both families configured. The common headers are appended after the actions, so an action
    /// that sets the same name is overwritten by the configured value.
    /// </summary>
    [VerifyTest]
    public async Task ActionsAndCommonHeadersBothApply()
    {
        var filter = Provider(configuration =>
            {
                configuration.Add(context => context.Response.Headers["X-Trace"] = "on");
                configuration.Add("X-Frame-Options", "DENY");
            })
            .ProvideFilter(HandlerInfo(), NoParameters);

        var context = await Run(filter);

        Assert.Equal("on", context.Response.Headers["X-Trace"].ToString());
        Assert.Equal("DENY", context.Response.Headers["X-Frame-Options"].ToString());
    }

    [VerifyTest]
    public async Task AMultiValueCommonHeaderKeepsEveryValue()
    {
        var filter = Provider(configuration =>
                configuration.Add("Vary", new StringValues(["Accept", "Accept-Encoding"]))
            )
            .ProvideFilter(HandlerInfo(), NoParameters);

        var context = await Run(filter);

        var vary = context.Response.Headers["Vary"];

        Assert.Equal(2, vary.Count);
        Assert.Equal("Accept", vary[0]);
        Assert.Equal("Accept-Encoding", vary[1]);
    }

    #region streamed filters

    [VerifyTest]
    public void TheStreamedFilterIsBuiltForTheItemType()
    {
        var filter = Provider().ProvideAsyncEnumerableFilter<string>(HandlerInfo(), NoParameters);

        Assert.IsType<AsyncEnumerableIoFilter<string>>(filter);
    }

    /// <summary>
    /// The two-argument overload exists for generated code that predates framings, and must keep
    /// answering newline-delimited JSON.
    /// </summary>
    [VerifyTest]
    public async Task TheTwoArgumentStreamedOverloadFramesAsNdjson()
    {
        var filter = Provider().ProvideAsyncEnumerableFilter<string>(HandlerInfo(), NoParameters);

        var context = Pipeline.Context(accept: null);

        context.Response.ResponseValue = Values();

        await Pipeline.Chain(context, filter).Next();

        Assert.Equal(NdjsonFraming.Instance.ContentType, context.Response.ContentType);
    }

    [VerifyTest]
    public async Task ANamedFramingIsUsedInsteadOfTheDefault()
    {
        var filter = Provider()
            .ProvideAsyncEnumerableFilter<string>(HandlerInfo(), NoParameters, SseFraming.Instance);

        var context = Pipeline.Context(accept: null);

        context.Response.ResponseValue = Values();

        await Pipeline.Chain(context, filter).Next();

        Assert.Equal(SseFraming.Instance.ContentType, context.Response.ContentType);
    }

    [VerifyTest]
    public async Task ConfiguredHeadersReachAStreamedResponseToo()
    {
        var filter = Provider(configuration => configuration.Add("X-Frame-Options", "DENY"))
            .ProvideAsyncEnumerableFilter<string>(HandlerInfo(), NoParameters);

        var context = Pipeline.Context();

        context.Response.ResponseValue = Values();

        await Pipeline.Chain(context, filter).Next();

        Assert.Equal("DENY", context.Response.Headers["X-Frame-Options"].ToString());
    }

    private static async IAsyncEnumerable<string> Values()
    {
        yield return "alpha";

        await Task.CompletedTask;
    }

    #endregion
}
