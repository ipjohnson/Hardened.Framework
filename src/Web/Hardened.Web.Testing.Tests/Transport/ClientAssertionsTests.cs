using System.Runtime.CompilerServices;
using Hardened.Requests.Abstract.Responses;
using Hardened.Web.Runtime.Responses;
using Hardened.Web.Testing;
using Hardened.Web.Testing.Tests.Transport;
using Xunit;

[assembly: TestClientRoute(typeof(ReadingRoute))]

namespace Hardened.Web.Testing.Tests.Transport;

/// <summary>What a fake client's method throws for a refusal.</summary>
public sealed class Refusal(int status, object? body, string? caveat = null, string? content = null)
    : Exception("refused")
{
    public int Status { get; } = status;

    public object? Body { get; } = body;

    public string? Caveat { get; } = caveat;

    public string? Content { get; } = content;
}

/// <summary>A validation refusal the way a Kiota client throws one: the field errors as a model.</summary>
public sealed record ValidationModel(IReadOnlyList<FieldModel> Errors);

public sealed record FieldModel(string Field, string Code);

/// <summary>What a fake client's method returns for a success.</summary>
public sealed record Reply(int Status, object? Body, IReadOnlyDictionary<string, string> Headers);

/// <summary>An expectation with two type arguments and no way to tell which is the body.</summary>
public sealed record Pair<TA, TB>(TA A, TB B) : IResponseExpectation<Pair<TA, TB>>
{
    public static int StatusCode => 200;

    public static Pair<TA, TB> FromResponse(
        object? body,
        IReadOnlyDictionary<string, string> headers
    ) => throw new NotSupportedException();
}

/// <summary>
/// A route that reads answers, in the shape a generator's package would: it recognises its own
/// two shapes and nothing else, and remembers the body type it was handed for the test to read.
/// </summary>
public sealed class ReadingRoute : ITestClientRoute, ITestClientReader
{
    private static readonly ConditionalWeakTable<
        VerificationGlue.Tests.TestContext,
        StrongBox<Type?>
    > BodyTypes = new();

    private static VerificationGlue.Tests.TestContext Running =>
        VerificationGlue.Tests.TestContext.Current!;

    public static Type? BodyTypeHanded =>
        BodyTypes.TryGetValue(Running, out var box) ? box.Value : null;

    public bool CanBuild(Type clientType) => false;

    public object Build(TestClientContext context, Type clientType) =>
        throw new NotSupportedException();

    public Task<ClientAnswer?> Read(object? result, Exception? thrown, Type? bodyType)
    {
        BodyTypes.AddOrUpdate(Running, new StrongBox<Type?>(bodyType));

        return Task.FromResult<ClientAnswer?>(
            thrown switch
            {
                Refusal refusal => new ClientAnswer(
                    refusal.Status,
                    refusal.Body,
                    Headers(),
                    refusal.Caveat,
                    refusal.Content
                ),
                null when result is Reply reply => new ClientAnswer(
                    reply.Status,
                    reply.Body,
                    reply.Headers
                ),
                _ => null,
            }
        );
    }

    public string Unreadable => "The reading route reads a Reply or a Refusal.";

    private static Dictionary<string, string> Headers() => new(StringComparer.OrdinalIgnoreCase);
}

/// <summary>
/// <c>Returns</c> and <c>ReturnsStatus</c> as the harness runs them: the call awaited, the answer
/// read by the first route that recognises it, the expectation built from the answer.
/// </summary>
/// <remarks>
/// The generator packages' own suites cover their readers; this covers the part between the test
/// and the reader, through a route that is nobody's generator.
/// </remarks>
public class ClientAssertionsTests
{
    [VerifyTest]
    public async Task AReturnedAnswerIsReadAsTheExpectation()
    {
        var reply = new Reply(
            201,
            "body",
            new Dictionary<string, string> { ["Location"] = "/todos/1" }
        );

        var created = await Task.FromResult(reply).Returns<Created<string>>();

        Assert.Equal("body", created.Value);
        Assert.Equal("/todos/1", created.Location);
    }

    [VerifyTest]
    public async Task AThrownAnswerIsReadAsTheExpectation()
    {
        var missing = await Task.FromException<string>(new Refusal(404, "nope"))
            .Returns<NotFound<string>>();

        Assert.Equal("nope", missing.Body);
    }

    [VerifyTest]
    [AllowNoChecks]
    public async Task ReturnsStatusReadsTheSameAnswers()
    {
        await Task.FromException<string>(new Refusal(404, null)).ReturnsStatus<NotFound>();
        await Task.FromResult(new Reply(204, null, Headers())).ReturnsStatus<NoContent>();
    }

    [VerifyTest]
    public async Task AnotherStatusFailsNamingBoth()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.FromException<string>(new Refusal(409, "taken")).Returns<NotFound<string>>()
        );

        Assert.Contains("Expected 404 (NotFound<String>)", failure.Message);
        Assert.Contains("answered 409 carrying a String", failure.Message);
    }

    /// <summary>The route's caveat is added to a failure about its answer, and only to a failure.</summary>
    [VerifyTest]
    public async Task TheCaveatIsAddedToAFailure()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.FromException<string>(new Refusal(404, null, "Nothing was deserialised."))
                .Returns<NotFound<string>>()
        );

        Assert.EndsWith("carried none. Nothing was deserialised.", failure.Message);
        Assert.NotNull(failure.InnerException);

        await Task.FromException<string>(new Refusal(404, null, "Nothing was deserialised."))
            .ReturnsStatus<NotFound>();
    }

    /// <summary>
    /// A validation refusal where a success was expected names each field that failed, read from the
    /// text where the route kept it, because a Refit route reads that text as the expectation's type.
    /// </summary>
    [VerifyTest]
    public async Task AFailureNamesTheFieldErrorsTheTextCarried()
    {
        const string content = """
            {"type":"ValidationError","errors":[{"field":"id","code":"range"},{"field":"title","code":"required"}]}
            """;

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.FromException<string>(new Refusal(400, "unread", content: content))
                .Returns<Ok<string>>()
        );

        Assert.EndsWith("Its errors: id (range), title (required).", failure.Message);

        var statusFailure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.FromException<string>(new Refusal(400, "unread", content: content))
                .ReturnsStatus<NoContent>()
        );

        Assert.EndsWith("Its errors: id (range), title (required).", statusFailure.Message);
    }

    /// <summary>Where there is no text, the field errors are read off the model the client produced.</summary>
    [VerifyTest]
    public async Task AFailureNamesTheFieldErrorsTheModelCarried()
    {
        var model = new ValidationModel([new FieldModel("quantity", "range")]);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.FromException<string>(new Refusal(400, model, "A caveat.")).Returns<Ok<string>>()
        );

        Assert.EndsWith(
            "carrying a ValidationModel. Its errors: quantity (range). A caveat.",
            failure.Message
        );
    }

    /// <summary>Text that is not a validation body adds nothing.</summary>
    [VerifyTest]
    public async Task TextWithNoFieldErrorsAddsNothing()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.FromException<string>(new Refusal(409, "taken", content: "not json"))
                .Returns<Ok<string>>()
        );

        Assert.EndsWith("answered 409 carrying a String.", failure.Message);
    }

    /// <summary>A failure no route recognises is not a refusal, and reaches the test as it was.</summary>
    [VerifyTest]
    public async Task AnExceptionNoRouteRecognisesIsRethrown()
    {
        await Assert.ThrowsAsync<TimeoutException>(() =>
            Task.FromException<string>(new TimeoutException()).Returns<NotFound<string>>()
        );
    }

    [VerifyTest]
    public async Task AResultNoRouteRecognisesFailsNamingWhatEachRouteReads()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.FromResult("plain").Returns<Ok<string>>()
        );

        Assert.Contains(
            "Returns<Ok<String>>() has no route that read this call, which returned a String.",
            failure.Message
        );
        Assert.Contains("The reading route reads a Reply or a Refusal.", failure.Message);
    }

    [VerifyTest]
    public async Task ACallReturningNothingSaysSo()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Nothing().ReturnsStatus<NoContent>()
        );

        Assert.Contains("which returned no value", failure.Message);
    }

    /// <summary>
    /// The body type handed to a reader is the expectation's type argument that is not a status
    /// marker, and nothing for an expectation that declares none or for a status alone.
    /// </summary>
    [VerifyTest]
    public async Task TheBodyTypeIsTheExpectationsTypeArgument()
    {
        await Task.FromResult(new Reply(200, 5, Headers())).Returns<Ok<int>>();
        Assert.Equal(typeof(int), ReadingRoute.BodyTypeHanded);

        await Task.FromResult(new Reply(418, "tea", Headers()))
            .Returns<Status<Http.ImATeapot, string>>();
        Assert.Equal(typeof(string), ReadingRoute.BodyTypeHanded);

        await Task.FromResult(new Reply(418, null, Headers())).Returns<Status<Http.ImATeapot>>();
        Assert.Null(ReadingRoute.BodyTypeHanded);

        await Task.FromResult(new Reply(204, null, Headers())).Returns<NoContent>();
        Assert.Null(ReadingRoute.BodyTypeHanded);

        await Task.FromResult(new Reply(404, "gone", Headers())).ReturnsStatus<NotFound>();
        Assert.Null(ReadingRoute.BodyTypeHanded);
    }

    /// <summary>An expectation with two candidates for the body is refused before the call is read.</summary>
    [VerifyTest]
    public async Task AnExpectationWithTwoBodyCandidatesIsRefused()
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.FromResult(new Reply(200, "a", Headers())).Returns<Pair<string, int>>()
        );

        Assert.Contains("Pair<String, Int32> has 2 type arguments", failure.Message);
    }

    /// <summary>A task that is not a Task&lt;T&gt; at all - Task.Delay's - carries no value either.</summary>
    [VerifyTest]
    public async Task ATaskWithNoResultTypeReturnsNoValue(CancellationToken cancellationToken)
    {
        var failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            Task.Delay(1, cancellationToken).ReturnsStatus<NoContent>()
        );

        Assert.Contains("which returned no value", failure.Message);
    }

    /// <summary>
    /// The readers come from the running test's assembly, so outside a test there is nothing to
    /// read through, and the failure says so rather than reading through nothing.
    /// </summary>
    [VerifyTest]
    public async Task OutsideARunningTestItSaysSo(CancellationToken cancellationToken)
    {
        Task<Exception?> probe;

        // A thread with no execution context flowed into it has no running test in the seam either.
        using (ExecutionContext.SuppressFlow())
        {
            probe = Task.Run(
                async () =>
                    await Record.ExceptionAsync(() => Task.FromResult("x").Returns<Ok<string>>()),
                cancellationToken
            );
        }

        var failure = Assert.IsType<InvalidOperationException>(await probe);

        Assert.Contains("needs a running test, and there is none", failure.Message);
    }

    /// <summary>An assembly that names no reader is told which attribute to declare.</summary>
    [VerifyTest]
    public void AnAssemblyNamingNoReaderIsToldWhatToDeclare()
    {
        var failure = Assert.Throws<InvalidOperationException>(() =>
            ClientAssertions.ReadersOf(typeof(string).Assembly, "Returns<Ok<String>>()")
        );

        Assert.Contains("System.Private.CoreLib names none", failure.Message);
        Assert.Contains("assembly attribute", failure.Message);
    }

    private static async Task Nothing() => await Task.Yield();

    private static Dictionary<string, string> Headers() => new(StringComparer.OrdinalIgnoreCase);
}
