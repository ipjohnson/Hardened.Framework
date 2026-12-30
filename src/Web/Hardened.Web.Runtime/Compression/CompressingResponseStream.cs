using System.Globalization;
using System.IO.Compression;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Headers;
using Hardened.Web.Runtime.Headers;
using Hardened.Web.Runtime.Responses;

namespace Hardened.Web.Runtime.Compression;

/// <summary>
/// The response body while <see cref="ResponseCompressionFilter"/> is in place: identity bytes in,
/// and either the same bytes or a compressed member out, decided on the first write.
/// </summary>
/// <remarks>
/// <para>
/// <b>The decision waits for the first write because that is when it can be made.</b> Choosing a
/// coding at filter entry is negotiation; whether to compress at all depends on the content type
/// and the status, and those are set by whatever writes the body. So the encoder is opened, and
/// the headers written, inside the first <c>Write</c> - which is still before any byte reaches
/// the transport, so the headers are final before the response starts on every host.
/// </para>
/// <para>
/// A flush before any write flushes the transport and decides nothing. On Kestrel that starts the
/// response, and a write arriving afterwards sees <c>ResponseStarted</c> and passes through,
/// because the headers it would need to change have already been sent.
/// </para>
/// <para>
/// The size of the first write is what <see cref="ICompressionConfiguration.MinimumResponseBytes"/>
/// is compared with, where the response states no <c>Content-Length</c>. The serializers, the views
/// and the response cache each write a small body whole, so nothing is held back to measure it. An
/// empty write is not the size of anything, so it waits for the write, the flush or the end of the
/// response that follows it.
/// </para>
/// <para>
/// A response the rules would compress says <c>Vary: Accept-Encoding</c> even when the request
/// accepted no coding the server offers, because its encoding still depends on that header. So the
/// filter puts this stream in place for every request, and <see cref="_coding"/> is null for one
/// that accepted nothing.
/// </para>
/// <para>
/// <see cref="Position"/> is the count of bytes accepted, which is what the API Gateway host's
/// started check reads and what the testing response reads for the same purpose.
/// </para>
/// </remarks>
internal sealed class CompressingResponseStream : Stream
{
    private readonly IExecutionContext _context;
    private readonly Stream _transport;
    private readonly string? _coding;
    private readonly ICompressionPredicate? _predicate;
    private readonly ICompressionConfiguration _configuration;
    private Stream? _target;
    private Stream? _encoder;
    private long _accepted;
    private bool _wroteEmpty;

    public CompressingResponseStream(
        IExecutionContext context,
        Stream transport,
        string? coding,
        ICompressionPredicate? predicate,
        ICompressionConfiguration configuration
    )
    {
        _context = context;
        _transport = transport;
        _coding = coding;
        _predicate = predicate;
        _configuration = configuration;
    }

    public override bool CanRead => false;

    public override bool CanSeek => false;

    public override bool CanWrite => true;

    public override long Length => _accepted;

    public override long Position
    {
        get => _accepted;
        set => throw new NotSupportedException();
    }

    public override void Flush() => FlushTarget().Flush();

    public override Task FlushAsync(CancellationToken cancellationToken) =>
        FlushTarget().FlushAsync(cancellationToken);

    public override void Write(byte[] buffer, int offset, int count)
    {
        if (Defers(count))
        {
            return;
        }

        Target(count).Write(buffer, offset, count);

        _accepted += count;
    }

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        if (Defers(buffer.Length))
        {
            return;
        }

        Target(buffer.Length).Write(buffer);

        _accepted += buffer.Length;
    }

    public override void WriteByte(byte value)
    {
        Target(1).WriteByte(value);

        _accepted++;
    }

    public override async Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken
    )
    {
        if (Defers(count))
        {
            return;
        }

        await Target(count).WriteAsync(buffer.AsMemory(offset, count), cancellationToken);

        _accepted += count;
    }

    public override async ValueTask WriteAsync(
        ReadOnlyMemory<byte> buffer,
        CancellationToken cancellationToken = default
    )
    {
        if (Defers(buffer.Length))
        {
            return;
        }

        await Target(buffer.Length).WriteAsync(buffer, cancellationToken);

        _accepted += buffer.Length;
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    /// <summary>
    /// Writes the trailer. Never closes the transport, which the host completes.
    /// </summary>
    public override async ValueTask DisposeAsync()
    {
        DecideEmptyBody();

        if (_encoder != null)
        {
            await _encoder.DisposeAsync();
        }

        await base.DisposeAsync();
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            DecideEmptyBody();

            _encoder?.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// Whether a write is left out of the decision because it is empty and nothing came before it.
    /// </summary>
    private bool Defers(int count)
    {
        if (_target != null || count > 0)
        {
            return false;
        }

        _wroteEmpty = true;

        return true;
    }

    /// <summary>
    /// A flush sends the headers, so a deferred empty write is decided here. With nothing written
    /// there is nothing to decide.
    /// </summary>
    private Stream FlushTarget() => _wroteEmpty ? Target(0) : _target ?? _transport;

    /// <summary>
    /// A body that was only ever empty writes is an empty body, and carries the same headers.
    /// </summary>
    private void DecideEmptyBody()
    {
        if (_wroteEmpty)
        {
            Target(0);
        }
    }

    /// <summary>
    /// Where the bytes go, chosen once.
    /// </summary>
    /// <param name="firstWrite">The size of the write that is asking.</param>
    private Stream Target(int firstWrite)
    {
        if (_target != null)
        {
            return _target;
        }

        var response = _context.Response;

        if (!Compresses(response))
        {
            return _target = _transport;
        }

        VaryHeader.Add(response.Headers, KnownHeaders.AcceptEncoding);

        if (_coding == null || BelowMinimum(response, firstWrite))
        {
            return _target = _transport;
        }

        response.Headers[KnownHeaders.ContentEncoding] = _coding;

        // Whatever was announced measured the identity bytes. The transport frames what is
        // actually written.
        response.Headers.Remove(KnownHeaders.ContentLength);

        // A strong validator names one exact byte sequence, and these are not those bytes. Weak
        // keeps the validator usable for a conditional request while saying so, which is what
        // ASP.NET Core's compression does with the same header.
        if (
            response.Headers.TryGetValue(KnownHeaders.ETag, out var etag)
            && etag.Count == 1
            && etag[0] is { Length: > 0 } strong
            && !strong.StartsWith("W/", StringComparison.Ordinal)
        )
        {
            response.Headers[KnownHeaders.ETag] = "W/" + strong;
        }

        // For the API Gateway host, which base64-encodes a binary body and would otherwise decode
        // these bytes as UTF-8.
        response.IsBinary = true;

        _encoder = string.Equals(_coding, KnownEncoding.Br, StringComparison.OrdinalIgnoreCase)
            ? new BrotliStream(_transport, _configuration.Level, leaveOpen: true)
            : new GZipStream(_transport, _configuration.Level, leaveOpen: true);

        return _target = _encoder;
    }

    /// <summary>
    /// The decision, in order: a response that has started or already carries a coding is left
    /// alone; so is a status with no body or a byte range, since an offset into a compressed
    /// stream is not an offset into the resource; then the operation's predicate over the
    /// handler's value where there is one, and the configured media-type rule otherwise.
    /// </summary>
    private bool Compresses(IExecutionResponse response)
    {
        if (response.ResponseStarted || response.Headers.ContainsKey(KnownHeaders.ContentEncoding))
        {
            return false;
        }

        if (response.Status is 204 or 206 or 304)
        {
            return false;
        }

        // A hit replayed from the response cache carries no handler value, so a predicate is not
        // consulted there and the default rule applies. See ICompressionPredicate.
        if (_predicate != null && response.ResponseValue is { } value)
        {
            return _predicate.ShouldCompress(value, _context);
        }

        return _configuration.Compresses(response.ContentType);
    }

    /// <summary>
    /// Whether the body is too small to compress. Asked only of a response that
    /// <see cref="Compresses"/> admitted, so a predicate that was asked has said to compress it.
    /// </summary>
    private bool BelowMinimum(IExecutionResponse response, int firstWrite)
    {
        // Each item of a stream is a write of its own, and a Stream is copied in pieces of its own
        // choosing, so the first write of either says nothing about the size of the body.
        if (
            _context.HandlerInfo is { StreamsResponse: true }
            || response.ResponseValue is Stream
            || (_predicate != null && response.ResponseValue != null)
        )
        {
            return false;
        }

        return (AnnouncedLength(response) ?? firstWrite) < _configuration.MinimumResponseBytes;
    }

    private static long? AnnouncedLength(IExecutionResponse response) =>
        response.Headers.TryGetValue(KnownHeaders.ContentLength, out var value)
        && long.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out var length)
            ? length
            : null;
}
