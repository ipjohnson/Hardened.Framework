using System.IO.Compression;

namespace Hardened.Web.Runtime.Compression;

/// <summary>
/// How responses are compressed and how far a compressed request is allowed to grow.
/// </summary>
/// <remarks>
/// <para>
/// In <c>Hardened.Requests.Runtime</c> rather than beside the response filter, because the
/// request-side filter reads <see cref="MaxDecompressedRequestBytes"/> from it and that filter
/// runs on every host, including the ones that never negotiate a response coding.
/// </para>
/// <para>
/// Registered by the request module with its defaults, so an application that never enables
/// response compression still has a cap on request decompression. Amend it with
/// <c>services.ConfigureCompression</c>.
/// </para>
/// </remarks>
public interface ICompressionConfiguration
{
    /// <summary>
    /// The content codings the server offers, in preference order.
    /// </summary>
    /// <remarks>
    /// The first coding the client accepts is used. An operation's <c>Favor</c> moves one of these
    /// to the front for that operation; it cannot add one that is not listed here.
    /// </remarks>
    IReadOnlyList<string> Encodings { get; }

    /// <summary>
    /// The level handed to both encoders.
    /// </summary>
    CompressionLevel Level { get; }

    /// <summary>
    /// The media types the default rule compresses, as patterns.
    /// </summary>
    /// <remarks>
    /// A pattern is an exact media type, <c>type/*</c>, or <c>type/*+suffix</c>. Parameters on the
    /// response's content type are ignored. A predicate on an operation replaces this rule for
    /// that operation.
    /// </remarks>
    IReadOnlyList<string> MediaTypes { get; }

    /// <summary>
    /// Media types the default rule leaves alone even where a pattern would admit them.
    /// </summary>
    IReadOnlyList<string> ExcludedMediaTypes { get; }

    /// <summary>
    /// The size in bytes below which a response is sent uncompressed, or 0 to compress every size.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Compared with the response's <c>Content-Length</c> where it states one, and with the first
    /// write of the body otherwise. The framework's serializers write a small body in one write, so
    /// that write is the size of the body. A handler that writes its own body in pieces smaller
    /// than this is not compressed, whatever the pieces add up to.
    /// </para>
    /// <para>
    /// Does not apply to a handler that streams its response, to a handler that returned a
    /// <see cref="Stream"/>, or where the operation's <see cref="ICompressionPredicate"/> said to
    /// compress.
    /// </para>
    /// <para>
    /// A default rather than an abstract member, so an implementation compiled before it existed
    /// keeps loading and compresses every size, as it did then.
    /// </para>
    /// </remarks>
    long MinimumResponseBytes => 0;

    /// <summary>
    /// The most a compressed request body may decode to before the request is refused with a 413.
    /// </summary>
    long MaxDecompressedRequestBytes { get; }

    /// <summary>
    /// Whether the default rule compresses a response of <paramref name="contentType"/>.
    /// </summary>
    bool Compresses(string? contentType);
}
