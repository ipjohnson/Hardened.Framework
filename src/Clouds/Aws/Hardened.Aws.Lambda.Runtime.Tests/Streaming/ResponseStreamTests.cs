using System.Text;
using Hardened.Aws.Lambda.Runtime.Streaming;
using Xunit;

namespace Hardened.Aws.Lambda.Runtime.Tests.Streaming;

/// <summary>
/// The body of a response in stream mode: a pipe the pipeline writes into, opened onto the Lambda
/// response stream at the first byte and pumped until completion.
/// </summary>
public class ResponseStreamTests
{
    /// <summary>
    /// A memory stream that says when it has been written to, so a test waits for the pump rather
    /// than sleeping, and that can be told to refuse every write.
    /// </summary>
    private sealed class Target : MemoryStream
    {
        private readonly TaskCompletionSource _firstWrite = new(
            TaskCreationOptions.RunContinuationsAsynchronously
        );

        public Task FirstWrite => _firstWrite.Task;

        public Exception? FailWith { get; init; }

        public override ValueTask WriteAsync(
            ReadOnlyMemory<byte> buffer,
            CancellationToken cancellationToken = default
        )
        {
            if (FailWith != null)
            {
                throw FailWith;
            }

            var result = base.WriteAsync(buffer, cancellationToken);
            _firstWrite.TrySetResult();

            return result;
        }

        public string Text => Encoding.UTF8.GetString(ToArray());
    }

    private sealed class Opener
    {
        public Target Target { get; init; } = new();

        public int Opened { get; private set; }

        public Stream Open()
        {
            Opened++;

            return Target;
        }
    }

    private static byte[] Bytes(string text) => Encoding.UTF8.GetBytes(text);

    [VerifyTest]
    public void TheStreamIsWriteOnly()
    {
        var stream = new ResponseStream(new Opener().Open);

        Assert.True(stream.CanWrite);
        Assert.False(stream.CanRead);
        Assert.False(stream.CanSeek);
    }

    [VerifyTest]
    public void ANewStreamHasWrittenNothingAndOpenedNothing()
    {
        var opener = new Opener();
        var stream = new ResponseStream(opener.Open);

        Assert.Equal(0, stream.Length);
        Assert.Equal(0, stream.Position);
        Assert.False(stream.HasResponseStarted);
        Assert.Equal(0, opener.Opened);
    }

    /// <summary>
    /// The Lambda stream opens at the first byte and not before. Opening earlier would commit the
    /// prelude before the pipeline had finished deciding the status and headers.
    /// </summary>
    [VerifyTest]
    public async Task TheFirstWriteOpensTheLambdaStream(CancellationToken cancellationToken)
    {
        var opener = new Opener();
        var stream = new ResponseStream(opener.Open);

        await stream.WriteAsync(Bytes("x"), cancellationToken);

        Assert.True(stream.HasResponseStarted);
        Assert.Equal(1, opener.Opened);
    }

    /// <summary>
    /// The bootstrap allows one stream per invocation and throws on a second, so however many
    /// writes and flushes follow, the opener runs once.
    /// </summary>
    [VerifyTest]
    public async Task TheLambdaStreamOpensOnce(CancellationToken cancellationToken)
    {
        var opener = new Opener();
        var stream = new ResponseStream(opener.Open);

        await stream.WriteAsync(Bytes("a"), cancellationToken);
        stream.Write(Bytes("b"), 0, 1);
        stream.WriteByte((byte)'c');
        await stream.FlushAsync(cancellationToken);
        await stream.CompleteAsync();

        Assert.Equal(1, opener.Opened);
        Assert.Equal("abc", opener.Target.Text);
    }

    /// <summary>
    /// An asynchronous write is on its way before the writer continues: the pump takes it as soon
    /// as the pipe hands it over, with no timer in between. The hand-rolled host coalesced on a
    /// 100 ms clock.
    /// </summary>
    [VerifyTest]
    public async Task AnAsyncWriteReachesTheLambdaStreamWithoutWaitingForCompletion(
        CancellationToken cancellationToken
    )
    {
        var opener = new Opener();
        var stream = new ResponseStream(opener.Open);

        await stream.WriteAsync(Bytes("first item"), cancellationToken);
        await opener.Target.FirstWrite.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Equal("first item", opener.Target.Text);
    }

    /// <summary>
    /// Synchronous writes sit in the pipe until something flushes. Completion is that something for
    /// a serializer that never does.
    /// </summary>
    [VerifyTest]
    public async Task SynchronousWritesReachTheLambdaStreamAtCompletion()
    {
        var opener = new Opener();
        var stream = new ResponseStream(opener.Open);

        stream.Write(Bytes("hello"), 0, 5);
        stream.WriteByte((byte)'!');

        Assert.Equal(6, stream.Length);
        Assert.True(stream.HasResponseStarted);

        await stream.CompleteAsync();

        Assert.Equal("hello!", opener.Target.Text);
    }

    [VerifyTest]
    public async Task AnAsynchronousFlushSendsWhatSynchronousWritesLeftInThePipe(
        CancellationToken cancellationToken
    )
    {
        var opener = new Opener();
        var stream = new ResponseStream(opener.Open);

        stream.Write(Bytes("sync"), 0, 4);
        await stream.FlushAsync(cancellationToken);
        await opener.Target.FirstWrite.WaitAsync(TimeSpan.FromSeconds(5), cancellationToken);

        Assert.Equal("sync", opener.Target.Text);
    }

    /// <summary>
    /// A flush with nothing written opens the stream: it is how a handler sends the status and
    /// headers ahead of a slow body.
    /// </summary>
    [VerifyTest]
    public async Task AFlushWithNothingWrittenOpensTheLambdaStream(
        CancellationToken cancellationToken
    )
    {
        var opener = new Opener();
        var stream = new ResponseStream(opener.Open);

        await stream.FlushAsync(cancellationToken);

        Assert.True(stream.HasResponseStarted);
        Assert.Equal(1, opener.Opened);
    }

    /// <summary>
    /// The synchronous flush cannot wait on the pump without blocking the thread the pump needs,
    /// so it does nothing - and in particular does not open the stream.
    /// </summary>
    [VerifyTest]
    public void TheSynchronousFlushDoesNothing()
    {
        var opener = new Opener();
        var stream = new ResponseStream(opener.Open);

        stream.Flush();

        Assert.False(stream.HasResponseStarted);
        Assert.Equal(0, opener.Opened);
    }

    /// <summary>
    /// A response that never wrote has no stream to close; completing it must not open one, or a
    /// buffered function would stream an empty body on every invocation.
    /// </summary>
    [VerifyTest]
    public async Task CompletingAStreamThatNeverStartedOpensNothing()
    {
        var opener = new Opener();
        var stream = new ResponseStream(opener.Open);

        await stream.CompleteAsync();

        Assert.Equal(0, opener.Opened);
        Assert.False(stream.HasResponseStarted);
    }

    /// <summary>
    /// Completion returns only when every byte is on the Lambda stream, whatever the size. The
    /// bootstrap writes the terminator the moment the handler returns, and a write still in the
    /// pipe at that point would corrupt the chunked body.
    /// </summary>
    [VerifyTest]
    public async Task CompletionWaitsForEveryByte(CancellationToken cancellationToken)
    {
        var opener = new Opener();
        var stream = new ResponseStream(opener.Open);
        var large = new byte[1_000_000];
        Random.Shared.NextBytes(large);

        await stream.WriteAsync(large, cancellationToken);
        stream.Write(large, 0, large.Length);
        await stream.CompleteAsync();

        Assert.Equal(2_000_000, opener.Target.Length);
        Assert.Equal(large, opener.Target.ToArray().Take(1_000_000));
        Assert.Equal(large, opener.Target.ToArray().Skip(1_000_000));
    }

    [VerifyTest]
    public async Task SuccessiveWritesAccumulateInTheLength(CancellationToken cancellationToken)
    {
        var stream = new ResponseStream(new Opener().Open);

        await stream.WriteAsync(new byte[10], cancellationToken);
        await stream.WriteAsync(new byte[20].AsMemory(), cancellationToken);
        stream.Write(new byte[5], 0, 5);

        Assert.Equal(35, stream.Length);
        Assert.Equal(35, stream.Position);
    }

    /// <summary>
    /// The runtime refusing a write - a connection reset, a stream already failed - is the
    /// invocation's failure, surfaced where the host waits for the bytes.
    /// </summary>
    [VerifyTest]
    public async Task AWriteTheLambdaStreamRefusesSurfacesFromCompletion(
        CancellationToken cancellationToken
    )
    {
        var opener = new Opener
        {
            Target = new Target { FailWith = new IOException("connection reset") },
        };
        var stream = new ResponseStream(opener.Open);

        await stream.WriteAsync(Bytes("x"), cancellationToken);

        var failure = await Assert.ThrowsAsync<IOException>(stream.CompleteAsync);

        Assert.Equal("connection reset", failure.Message);
    }

    /// <summary>
    /// Position is how many bytes have gone out, not a cursor. Bytes already sent cannot be unsent.
    /// </summary>
    [VerifyTest]
    public void ThePositionCannotBeMoved()
    {
        var stream = new ResponseStream(new Opener().Open);

        Assert.Throws<NotSupportedException>(() => stream.Position = 10);
        Assert.Throws<NotSupportedException>(() => stream.Seek(0, SeekOrigin.Begin));
        Assert.Throws<NotSupportedException>(() => stream.SetLength(100));
    }

    [VerifyTest]
    public void ReadingIsNotSupported()
    {
        Assert.Throws<NotSupportedException>(() =>
            new ResponseStream(new Opener().Open).Read(new byte[1], 0, 1)
        );
    }
}
