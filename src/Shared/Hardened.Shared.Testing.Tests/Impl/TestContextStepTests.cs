using Hardened.Shared.Testing.Impl;
using Hardened.Shared.Testing.Tests.Infrastructure;
using Microsoft.Extensions.Logging;
using static Hardened.Shared.Testing.Tests.Infrastructure.ExactTypeSyntax;
using HardenedTestContext = Hardened.Shared.Testing.Impl.TestContext;

namespace Hardened.Shared.Testing.Tests.Impl;

/// <summary>
/// <c>ITestContext.Step</c> is how a Hardened test narrates itself: each step reports whether it
/// passed and how long it took, so a failure in CI names the step rather than a stack frame.
/// </summary>
/// <remarks>
/// <para>
/// The outcome and the duration are logged as named values in the message template, not as prose,
/// so these assert on the structured state. Asserting on the rendered string would pass just as
/// happily for a step logged as passing with a duration of "fail".
/// </para>
/// <para>
/// Steps are handed over as explicitly typed delegates rather than as lambdas written inline. The
/// four overloads differ only in the delegate they take, and several of them accept the same
/// lambda — so an inline lambda would let overload resolution decide which overload each test
/// covers, which is the one thing these tests are not allowed to leave to chance.
/// </para>
/// </remarks>
public partial class TestContextStepTests
{
    private static (ITestContext Context, RecordingLogger Logger) Context()
    {
        var logger = new RecordingLogger();

        return (new HardenedTestContext(CancellationToken.None, logger), logger);
    }

    private sealed class StepFailed : Exception
    {
        public StepFailed()
            : base("step failed") { }
    }

    /// <summary>
    /// Binds the <c>Task&lt;T&gt; Step&lt;T&gt;(Func&lt;Task&lt;T&gt;&gt;, …)</c> overload by
    /// signature, which naming it in a call cannot do — <c>Func&lt;Task&lt;T&gt;&gt;</c> is equally
    /// good an argument for the <c>Func&lt;T&gt;</c> overload with T bound to the task itself.
    /// </summary>
    private static Task<T> AsyncFuncStep<T>(
        ITestContext context,
        Func<Task<T>> step,
        string description,
        params object[] parameters
    )
    {
        Func<Func<Task<T>>, string, object[], Task<T>> overload = context.Step<T>;

        return overload(step, description, parameters);
    }

    // ---- the four overloads, passing ----------------------------------------------------------

    [VerifyTest]
    public void AnActionStepThatReturnsIsLoggedAsPassing()
    {
        var (context, logger) = Context();
        Action step = () => { };

        context.Step(step, "doing the thing");

        var entry = Single(logger.Entries);

        Verify(entry.Value("status") is "pass");
        Verify(entry.Level == LogLevel.Information);
    }

    [VerifyTest]
    public void AFuncStepHandsBackItsResultAndIsLoggedAsPassing()
    {
        var (context, logger) = Context();
        Func<int> step = () => 42;

        var result = context.Step(step, "computing the thing");

        Verify(result == 42);
        Verify(Single(logger.Entries).Value("status") is "pass");
    }

    [VerifyTest]
    public async Task AnAsyncStepThatCompletesIsLoggedAsPassing()
    {
        var (context, logger) = Context();
        Func<Task> step = () => Task.CompletedTask;

        await context.Step(step, "awaiting the thing");

        Verify(Single(logger.Entries).Value("status") is "pass");
    }

    [VerifyTest]
    public async Task AnAsyncFuncStepHandsBackItsResultAndIsLoggedAsPassing()
    {
        var (context, logger) = Context();

        var result = await AsyncFuncStep(
            context,
            () => Task.FromResult("value"),
            "awaiting the thing"
        );

        Verify(result == "value");
        Verify(Single(logger.Entries).Value("status") is "pass");
    }

    // ---- the four overloads, failing -----------------------------------------------------------

    /// <summary>
    /// A failing step is logged at Error, and the exception still reaches the caller — the log
    /// narrates the failure, it does not absorb it.
    /// </summary>
    [VerifyTest]
    public void AFailingActionStepIsLoggedAsFailingAndStillThrows()
    {
        var (context, logger) = Context();
        Action step = () => throw new StepFailed();

        ThrowsExactly<StepFailed>(() => context.Step(step, "doing the thing"));

        var entry = Single(logger.Entries);

        Verify(entry.Value("status") is "fail");
        Verify(entry.Level == LogLevel.Error);
    }

    [VerifyTest]
    public void AFailingFuncStepIsLoggedAsFailingAndStillThrows()
    {
        var (context, logger) = Context();
        Func<int> step = () => throw new StepFailed();

        ThrowsExactly<StepFailed>(() => context.Step(step, "computing"));

        var entry = Single(logger.Entries);

        Verify(entry.Value("status") is "fail");
        Verify(entry.Level == LogLevel.Error);
    }

    [VerifyTest]
    public async Task AFailingAsyncStepIsLoggedAsFailingAndStillThrows()
    {
        var (context, logger) = Context();
        Func<Task> step = () => Task.FromException(new StepFailed());

        await ThrowsExactlyAsync<StepFailed>(() => context.Step(step, "awaiting"));

        var entry = Single(logger.Entries);

        Verify(entry.Value("status") is "fail");
        Verify(entry.Level == LogLevel.Error);
    }

    [VerifyTest]
    public async Task AFailingAsyncFuncStepIsLoggedAsFailingAndStillThrows()
    {
        var (context, logger) = Context();

        await ThrowsExactlyAsync<StepFailed>(() =>
            AsyncFuncStep(context, () => Task.FromException<int>(new StepFailed()), "awaiting")
        );

        var entry = Single(logger.Entries);

        Verify(entry.Value("status") is "fail");
        Verify(entry.Level == LogLevel.Error);
    }

    // ---- what the log carries -----------------------------------------------------------------

    [VerifyTest]
    public void TheCallersDescriptionAndItsParametersReachTheLog()
    {
        var (context, logger) = Context();
        Action step = () => { };

        context.Step(step, "fetching {resource} for {user}", "orders", "ian");

        var entry = Single(logger.Entries);

        Verify(entry.Value("resource") is "orders");
        Verify(entry.Value("user") is "ian");
        Verify(entry.Message.Contains("orders"));
    }

    [VerifyTest]
    public void TheOutcomeLeadsTheMessageAndTheDurationEndsIt()
    {
        var (context, logger) = Context();
        Action step = () => { };

        context.Step(step, "doing the thing");

        var message = Single(logger.Entries).Message;

        Verify(message.StartsWith("pass - doing the thing - ", StringComparison.Ordinal));
        Verify(message.EndsWith("ms", StringComparison.Ordinal));
    }

    /// <summary>
    /// The duration is measured around the step, so a step that takes time reports it. Asserted
    /// against a floor an order of magnitude below what the step actually sleeps, because a loaded
    /// machine can only make the measurement larger.
    /// </summary>
    [VerifyTest]
    public void ThePassingDurationCoversTheWorkTheStepDid()
    {
        var (context, logger) = Context();
        Action step = () => Thread.Sleep(200);

        context.Step(step, "sleeping");

        var duration = IsExactly<double>(Single(logger.Entries).Value("duration"));

        Verify(duration >= 20, $"expected the logged duration to cover the step, was {duration}ms");
    }

    [VerifyTest]
    public void AFailingStepStillReportsHowLongItRanBeforeItFailed()
    {
        var (context, logger) = Context();
        Action step = () =>
        {
            Thread.Sleep(200);
            throw new StepFailed();
        };

        ThrowsExactly<StepFailed>(() => context.Step(step, "sleeping then failing"));

        var duration = IsExactly<double>(Single(logger.Entries).Value("duration"));

        Verify(duration >= 20, $"expected the logged duration to cover the step, was {duration}ms");
    }

    // ---- nesting ------------------------------------------------------------------------------

    /// <summary>
    /// Steps nest, and the inner one is reported first — it finishes first. A reader following the
    /// log sees the detail before the summary that contains it.
    /// </summary>
    [VerifyTest]
    public void ANestedStepIsReportedBeforeTheStepThatContainsIt()
    {
        var (context, logger) = Context();
        Action inner = () => { };
        Action outer = () => context.Step(inner, "inner");

        context.Step(outer, "outer");

        Verify(logger.Entries.Count == 2);
        Verify(logger.Entries[0].Message.Contains("inner"));
        Verify(logger.Entries[1].Message.Contains("outer"));
    }

    [VerifyTest]
    public void AContainingStepsDurationIncludesTheStepsInsideIt()
    {
        var (context, logger) = Context();
        Action inner = () => Thread.Sleep(100);
        Action outer = () => context.Step(inner, "inner");

        context.Step(outer, "outer");

        var innerDuration = IsExactly<double>(logger.Entries[0].Value("duration"));
        var outerDuration = IsExactly<double>(logger.Entries[1].Value("duration"));

        Verify(
            outerDuration >= innerDuration,
            $"outer step reported {outerDuration}ms, which is less than the inner {innerDuration}ms"
        );
    }

    /// <summary>
    /// A failure inside a nested step is not absorbed by the step containing it: the exception
    /// propagates, so both are reported as failures rather than one passing over the other.
    /// </summary>
    [VerifyTest]
    public void AFailureInsideANestedStepFailsBothSteps()
    {
        var (context, logger) = Context();
        Action inner = () => throw new StepFailed();
        Action outer = () => context.Step(inner, "inner");

        ThrowsExactly<StepFailed>(() => context.Step(outer, "outer"));

        Verify(logger.Entries.Count == 2);
        foreach (var entry in logger.Entries)
        {
            Verify(entry.Value("status") is "fail");
        }
    }

    [VerifyTest]
    public async Task AsyncStepsNestTheSameWayAsSynchronousOnes()
    {
        var (context, logger) = Context();

        var result = await AsyncFuncStep(
            context,
            () => AsyncFuncStep(context, () => Task.FromResult(7), "inner"),
            "outer"
        );

        Verify(result == 7);
        Verify(logger.Entries[0].Message.Contains("inner"));
        Verify(logger.Entries[1].Message.Contains("outer"));
    }
}
