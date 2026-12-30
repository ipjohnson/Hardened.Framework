using System.IO.Compression;
using System.Text;
using System.Text.Json;
using Hardened.Requests.Abstract.Caching;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Headers;
using Hardened.Requests.Runtime.Caching;
using Hardened.Requests.Runtime.Execution;
using Hardened.Requests.Runtime.Filters;
using Hardened.Requests.Runtime.QueryString;
using Hardened.Requests.Testing;
using Hardened.Web.Runtime.Compression;
using Hardened.Web.Runtime.Responses;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Primitives;
using NSubstitute;
using Xunit;

namespace Hardened.Web.Runtime.Tests.Compression;

/// <summary>
/// The response compression filter, driven with real request, response and chain objects and a
/// stage in the handler's position that writes what a serializer would.
///
/// <para>
/// Negotiation is decided at filter entry and asserted through the coding chosen; whether the
/// body is compressed at all is decided on the first write and asserted through the bytes that
/// reach the transport and the headers beside them.
/// </para>
/// </summary>
public class ResponseCompressionFilterTests
{
    /// <summary>Above the default minimum, so a test that is not about size does not meet it.</summary>
    private static readonly string Json = JsonOf(2_000);

    /// <summary>13 bytes, which gzip turns into 33.</summary>
    private const string SmallJson = """{"value":123}""";

    private const string Browser = "gzip, deflate, br, zstd";

    // ---------------------------------------------------------------- fixtures

    /// <summary>A JSON object of exactly <paramref name="length"/> bytes.</summary>
    private static string JsonOf(int length)
    {
        const string open = "{\"name\":\"";
        const string close = "\"}";

        return open + new string('x', length - open.Length - close.Length) + close;
    }

    private static IExecutionContext Context(
        string? acceptEncoding = Browser,
        IServiceProvider? services = null,
        string path = "/pets"
    )
    {
        var headers = new Dictionary<string, StringValues>(StringComparer.OrdinalIgnoreCase);

        if (acceptEncoding != null)
        {
            headers[KnownHeaders.AcceptEncoding] = acceptEncoding;
        }

        var request = new TestExecutionRequest(
            "GET",
            path,
            "application/json",
            new SimpleQueryStringCollection(new Dictionary<string, string>())
        )
        {
            Headers = headers,
        };

        var provider = services ?? new ServiceCollection().BuildServiceProvider();

        return new TestExecutionContext(
            provider,
            provider,
            Substitute.For<IKnownServices>(),
            request,
            new TestExecutionResponse(new MemoryStream()),
            CancellationToken.None
        );
    }

    private static ResponseCompressionFilter Filter(
        ICompressionPredicate? predicate = null,
        CompressionType favor = CompressionType.Default,
        CompressionConfiguration? configuration = null
    ) => new(predicate, favor, configuration ?? new CompressionConfiguration());

    /// <summary>No minimum, for a test whose first write is small on purpose.</summary>
    private static CompressionConfiguration EverySize() => new() { MinimumResponseBytes = 0 };

    /// <summary>
    /// Runs the filters over a final stage standing in for the serializer.
    /// </summary>
    private static async Task Run(
        IExecutionContext context,
        Func<IExecutionChain, Task> handler,
        params IExecutionFilter[] filters
    )
    {
        var chain = filters
            .Select<IExecutionFilter, Func<IExecutionContext, IExecutionFilter>>(filter =>
                _ => filter
            )
            .Append(_ => new Stage(handler))
            .ToList();

        await new ExecutionChain(chain, context).Next();
    }

    /// <summary>
    /// A handler that sets what a serializer would and writes <paramref name="body"/>.
    /// </summary>
    private static Func<IExecutionChain, Task> Writes(
        string body,
        string contentType = "application/json",
        int? status = null,
        object? value = null
    ) =>
        async chain =>
        {
            var response = chain.Context.Response;

            response.Status = status;
            response.ContentType = contentType;
            response.ResponseValue = value;

            await response.Body.WriteAsync(Encoding.UTF8.GetBytes(body));
        };

    private static byte[] Transport(IExecutionContext context) =>
        ((MemoryStream)context.Response.Body).ToArray();

    private static string Encoding_(IExecutionContext context) =>
        context.Response.Headers.TryGetValue(KnownHeaders.ContentEncoding, out var value)
            ? value.ToString()
            : "";

    private static bool LooksGzip(byte[] bytes) =>
        bytes.Length > 2 && bytes[0] == 0x1f && bytes[1] == 0x8b;

    private static string Decode(byte[] bytes, string coding)
    {
        using var input = new MemoryStream(bytes);
        using Stream decoder =
            coding == KnownEncoding.Br
                ? new BrotliStream(input, CompressionMode.Decompress)
                : new GZipStream(input, CompressionMode.Decompress);
        using var reader = new StreamReader(decoder, Encoding.UTF8);

        return reader.ReadToEnd();
    }

    private sealed class Stage : IExecutionFilter
    {
        private readonly Func<IExecutionChain, Task> _body;

        public Stage(Func<IExecutionChain, Task> body)
        {
            _body = body;
        }

        public Task Execute(IExecutionChain chain) => _body(chain);
    }

    /// <summary>Answers what the test says, and remembers what it was shown.</summary>
    private sealed class Predicate : ICompressionPredicate
    {
        private readonly bool _answer;

        public Predicate(bool answer)
        {
            _answer = answer;
        }

        public List<object> Seen { get; } = [];

        public static ICompressionPredicate Create(object[] args) => new Predicate(true);

        public bool ShouldCompress(object value, IExecutionContext context)
        {
            Seen.Add(value);

            return _answer;
        }
    }

    // ---------------------------------------------------------------- negotiation

    [VerifyTest]
    public async Task ABrowserHeaderGetsGzip()
    {
        var context = Context(Browser);

        await Run(context, Writes(Json), Filter());

        Assert.Equal("gzip", Encoding_(context));
        Assert.True(LooksGzip(Transport(context)));
        Assert.Equal(Json, Decode(Transport(context), KnownEncoding.GZip));
    }

    [VerifyTest]
    public async Task BrotliIsChosenWhenFavouredAndAccepted()
    {
        var context = Context(Browser);

        await Run(context, Writes(Json), Filter(favor: CompressionType.Br));

        Assert.Equal("br", Encoding_(context));
        Assert.Equal(Json, Decode(Transport(context), KnownEncoding.Br));
    }

    [VerifyTest]
    public async Task GzipIsChosenWhenFavouredAheadOfAConfiguredBrotli()
    {
        var context = Context(Browser);
        var configuration = new CompressionConfiguration
        {
            Encodings = [KnownEncoding.Br, KnownEncoding.GZip],
        };

        await Run(
            context,
            Writes(Json),
            Filter(favor: CompressionType.GZip, configuration: configuration)
        );

        Assert.Equal("gzip", Encoding_(context));
    }

    [VerifyTest]
    public async Task AFavouredCodingTheClientDoesNotAcceptFallsBackToTheOrder()
    {
        var context = Context("gzip");

        await Run(context, Writes(Json), Filter(favor: CompressionType.Br));

        Assert.Equal("gzip", Encoding_(context));
    }

    /// <summary>
    /// An operation reorders the codings the application offers; it cannot re-enable one the
    /// application turned off.
    /// </summary>
    [VerifyTest]
    public async Task AFavouredCodingTheConfigurationDoesNotOfferIsNotUsed()
    {
        var context = Context(Browser);
        var configuration = new CompressionConfiguration { Encodings = [KnownEncoding.GZip] };

        await Run(
            context,
            Writes(Json),
            Filter(favor: CompressionType.Br, configuration: configuration)
        );

        Assert.Equal("gzip", Encoding_(context));
    }

    [VerifyTest]
    public async Task TheConfiguredOrderDecidesWhenNothingIsFavoured()
    {
        var context = Context(Browser);
        var configuration = new CompressionConfiguration
        {
            Encodings = [KnownEncoding.Br, KnownEncoding.GZip],
        };

        await Run(context, Writes(Json), Filter(configuration: configuration));

        Assert.Equal("br", Encoding_(context));
    }

    /// <summary>
    /// Served identity, and still varying on <c>Accept-Encoding</c>: the same request with gzip in
    /// it gets a different body. A shared cache that stored this answer without being told so
    /// would treat the resource as the same for every coding.
    /// </summary>
    [VerifyTest]
    [Row(null)]
    [Row("")]
    [Row("identity")]
    [Row("deflate, zstd")]
    public async Task AClientAcceptingNothingOfferedIsServedIdentity(string? acceptEncoding)
    {
        var context = Context(acceptEncoding);

        await Run(context, Writes(Json), Filter());

        Assert.Equal("", Encoding_(context));
        Assert.Equal(Json, Encoding.UTF8.GetString(Transport(context)));
        Assert.Equal("Accept-Encoding", context.Response.Headers[KnownHeaders.Vary].ToString());
    }

    /// <summary>
    /// A response the filter would not compress for any request is the same bytes whatever the
    /// request accepts, so it does not vary.
    /// </summary>
    [VerifyTest]
    [Row(null)]
    [Row(Browser)]
    public async Task AResponseTheFilterWouldNeverCompressDoesNotVary(string? acceptEncoding)
    {
        var context = Context(acceptEncoding);

        await Run(context, Writes("png bytes", contentType: "image/png"), Filter());

        Assert.Equal("", Encoding_(context));
        Assert.False(context.Response.Headers.ContainsKey(KnownHeaders.Vary));
    }

    [VerifyTest]
    public async Task AResponseAPredicateDeclinesDoesNotVary()
    {
        var context = Context(acceptEncoding: null);

        await Run(context, Writes(Json, value: new object()), Filter(new Predicate(false)));

        Assert.False(context.Response.Headers.ContainsKey(KnownHeaders.Vary));
    }

    /// <summary>
    /// API Gateway delivers header names lowercased.
    /// </summary>
    [VerifyTest]
    public async Task TheAcceptHeaderIsReadWhateverItsCase()
    {
        var headers = new Dictionary<string, StringValues> { ["accept-encoding"] = "gzip" };
        var request = new TestExecutionRequest(
            "GET",
            "/pets",
            "application/json",
            new SimpleQueryStringCollection(new Dictionary<string, string>())
        )
        {
            Headers = headers,
        };
        var provider = new ServiceCollection().BuildServiceProvider();
        var context = new TestExecutionContext(
            provider,
            provider,
            Substitute.For<IKnownServices>(),
            request,
            new TestExecutionResponse(new MemoryStream()),
            CancellationToken.None
        );

        await Run(context, Writes(Json), Filter());

        Assert.Equal("gzip", Encoding_(context));
    }

    // ---------------------------------------------------------------- headers

    [VerifyTest]
    public async Task ACompressedResponseVariesOnAcceptEncoding()
    {
        var context = Context();

        await Run(context, Writes(Json), Filter());

        Assert.Equal("Accept-Encoding", context.Response.Headers[KnownHeaders.Vary].ToString());
    }

    /// <summary>
    /// The CORS filter runs first and says <c>Origin</c>. Assigning here would erase that, which
    /// is the one thing a shared cache must not be allowed to forget.
    /// </summary>
    [VerifyTest]
    [Row(Browser)]
    [Row(null)]
    public async Task VaryIsMergedWithWhatWasAlreadyThere(string? acceptEncoding)
    {
        var context = Context(acceptEncoding);

        context.Response.Headers[KnownHeaders.Vary] = KnownHeaders.Origin;

        await Run(context, Writes(Json), Filter());

        Assert.Equal(
            "Origin, Accept-Encoding",
            context.Response.Headers[KnownHeaders.Vary].ToString()
        );
    }

    [VerifyTest]
    public async Task AnAnnouncedContentLengthIsDropped()
    {
        var context = Context();

        await Run(
            context,
            async chain =>
            {
                chain.Context.Response.Headers[KnownHeaders.ContentLength] = Json.Length.ToString();

                await Writes(Json)(chain);
            },
            Filter()
        );

        Assert.False(context.Response.Headers.ContainsKey(KnownHeaders.ContentLength));
    }

    /// <summary>
    /// A strong validator names one exact byte sequence, and a compressed body is a different one.
    /// Weakened rather than dropped, so a conditional request can still be answered.
    /// </summary>
    [VerifyTest]
    [Row("\"abc\"", "W/\"abc\"")]
    [Row("W/\"abc\"", "W/\"abc\"")]
    public async Task AStrongETagBecomesWeakOnACompressedResponse(string before, string after)
    {
        var context = Context();

        await Run(
            context,
            async chain =>
            {
                chain.Context.Response.Headers[KnownHeaders.ETag] = before;

                await Writes(Json)(chain);
            },
            Filter()
        );

        Assert.Equal(after, context.Response.Headers[KnownHeaders.ETag].ToString());
    }

    [VerifyTest]
    public async Task AnETagIsLeftAloneOnAnIdentityResponse()
    {
        var context = Context(acceptEncoding: null);

        await Run(
            context,
            async chain =>
            {
                chain.Context.Response.Headers[KnownHeaders.ETag] = "\"abc\"";

                await Writes(Json)(chain);
            },
            Filter()
        );

        Assert.Equal("\"abc\"", context.Response.Headers[KnownHeaders.ETag].ToString());
    }

    [VerifyTest]
    public async Task ACompressedResponseIsMarkedBinaryForTheLambdaHttpHost()
    {
        var compressed = Context();
        var plain = Context(acceptEncoding: null);

        await Run(compressed, Writes(Json), Filter());
        await Run(plain, Writes(Json), Filter());

        Assert.True(compressed.Response.IsBinary);
        Assert.False(plain.Response.IsBinary);
    }

    /// <summary>
    /// How the OpenAPI document and a precompressed static file are left alone without knowing
    /// about the filter: they set the header before they write.
    /// </summary>
    [VerifyTest]
    public async Task AResponseAlreadyCarryingAContentEncodingIsPassedThrough()
    {
        var context = Context();
        var already = Encoding.UTF8.GetBytes("already gzip bytes");

        await Run(
            context,
            async chain =>
            {
                chain.Context.Response.ContentType = "application/json";
                chain.Context.Response.Headers[KnownHeaders.ContentEncoding] = "gzip";

                await chain.Context.Response.Body.WriteAsync(already);
            },
            Filter()
        );

        Assert.Equal(already, Transport(context));
        Assert.Equal("gzip", Encoding_(context));
        Assert.False(context.Response.Headers.ContainsKey(KnownHeaders.Vary));
    }

    [VerifyTest]
    [Row(204)]
    [Row(206)]
    [Row(304)]
    public async Task AStatusWithNoBodyOrAByteRangeIsPassedThrough(int status)
    {
        var context = Context();

        await Run(context, Writes(Json, status: status), Filter());

        Assert.Equal("", Encoding_(context));
        Assert.Equal(Json, Encoding.UTF8.GetString(Transport(context)));
        Assert.False(context.Response.Headers.ContainsKey(KnownHeaders.Vary));
    }

    [VerifyTest]
    public async Task AnErrorResponseIsCompressedLikeAnyOther()
    {
        var context = Context();

        await Run(context, Writes(Json, status: 500), Filter());

        Assert.Equal("gzip", Encoding_(context));
    }

    /// <summary>
    /// Nothing written is nothing to compress: no encoder is opened and no header written, so an
    /// empty 200 does not go out labelled as a gzip member of zero bytes.
    /// </summary>
    [VerifyTest]
    public async Task AResponseThatWritesNothingCarriesNoCoding()
    {
        var context = Context();

        await Run(
            context,
            chain =>
            {
                chain.Context.Response.ContentType = "application/json";

                return Task.CompletedTask;
            },
            Filter()
        );

        Assert.Equal("", Encoding_(context));
        Assert.Empty(Transport(context));
    }

    /// <summary>
    /// A flush before any write decides nothing, so the write that follows still gets the
    /// decision it would have had.
    /// </summary>
    [VerifyTest]
    public async Task AFlushBeforeTheFirstWriteLeavesTheDecisionOpen()
    {
        var context = Context();

        await Run(
            context,
            async chain =>
            {
                await chain.Context.Response.Body.FlushAsync();

                await Writes(Json)(chain);
            },
            Filter()
        );

        Assert.Equal("gzip", Encoding_(context));
        Assert.Equal(Json, Decode(Transport(context), KnownEncoding.GZip));
    }

    // ---------------------------------------------------------------- the rule

    [VerifyTest]
    [Row("application/octet-stream")]
    [Row("image/png")]
    [Row("text/event-stream")]
    public async Task AMediaTypeOutsideTheListIsPassedThrough(string contentType)
    {
        var context = Context();

        await Run(context, Writes(Json, contentType: contentType), Filter());

        Assert.Equal("", Encoding_(context));
        Assert.Equal(Json, Encoding.UTF8.GetString(Transport(context)));
    }

    [VerifyTest]
    public async Task APredicateIsConsultedWithTheHandlersValue()
    {
        var context = Context();
        var predicate = new Predicate(answer: false);
        var value = new List<int> { 1, 2, 3 };

        await Run(context, Writes(Json, value: value), Filter(predicate));

        Assert.Same(value, Assert.Single(predicate.Seen));
        Assert.Equal("", Encoding_(context));
        Assert.Equal(Json, Encoding.UTF8.GetString(Transport(context)));
    }

    /// <summary>
    /// A predicate replaces the media-type rule for its operation, so it can opt in a type the
    /// default list leaves out.
    /// </summary>
    [VerifyTest]
    public async Task APredicateCanOptInATypeTheListLeavesOut()
    {
        var context = Context();

        await Run(
            context,
            Writes(Json, contentType: "application/octet-stream", value: new object()),
            Filter(new Predicate(true))
        );

        Assert.Equal("gzip", Encoding_(context));
    }

    /// <summary>
    /// A hit replayed from the cache carries no handler value, so there is nothing to show a
    /// predicate and the default rule applies instead.
    /// </summary>
    [VerifyTest]
    public async Task APredicateIsSkippedWhenTheResponseCarriesNoValue()
    {
        var context = Context();
        var predicate = new Predicate(answer: false);

        await Run(context, Writes(Json, value: null), Filter(predicate));

        Assert.Empty(predicate.Seen);
        Assert.Equal("gzip", Encoding_(context));
    }

    // ---------------------------------------------------------------- the body stream

    /// <summary>
    /// What the API Gateway host reads to decide whether the response has started, and what the
    /// testing response reads for the same purpose: bytes accepted, not bytes emitted.
    /// </summary>
    [VerifyTest]
    public async Task TheBodyReportsItsPositionAsBytesAccepted()
    {
        var context = Context();
        long position = -1;

        await Run(
            context,
            async chain =>
            {
                await Writes(Json)(chain);

                position = chain.Context.Response.Body.Position;
            },
            Filter()
        );

        Assert.Equal(Encoding.UTF8.GetByteCount(Json), position);
    }

    /// <summary>
    /// The synchronous members, which a view engine or a raw writer may use. They reach the same
    /// encoder as the asynchronous ones, and the wrapper is write-only. The minimum is off because
    /// the first of these writes is one byte.
    /// </summary>
    [VerifyTest]
    public async Task TheSynchronousWritesReachTheSameEncoder()
    {
        var context = Context();
        var bytes = Encoding.UTF8.GetBytes(Json);

        await Run(
            context,
            chain =>
            {
                var response = chain.Context.Response;
                var body = response.Body;

                response.ContentType = "application/json";

                Assert.True(body.CanWrite);
                Assert.False(body.CanRead);
                Assert.False(body.CanSeek);

                body.WriteByte(bytes[0]);
                body.Write(bytes, 1, 3);
                body.Write(bytes.AsSpan(4));
                body.Flush();

                Assert.Equal(bytes.Length, body.Length);

                Assert.Throws<NotSupportedException>(() => body.Position = 0);
                Assert.Throws<NotSupportedException>(() => body.Read(new byte[1], 0, 1));
                Assert.Throws<NotSupportedException>(() => body.Seek(0, SeekOrigin.Begin));
                Assert.Throws<NotSupportedException>(() => body.SetLength(0));

                return Task.CompletedTask;
            },
            Filter(configuration: EverySize())
        );

        Assert.Equal("gzip", Encoding_(context));
        Assert.Equal(Json, Decode(Transport(context), KnownEncoding.GZip));
    }

    [VerifyTest]
    public async Task TheTransportIsRestoredAfterTheChain()
    {
        var context = Context();
        var transport = context.Response.Body;

        await Run(context, Writes(Json), Filter());

        Assert.Same(transport, context.Response.Body);
    }

    /// <summary>
    /// A class-level and a method-level declaration both install a filter. The inner one finds the
    /// body already wrapped and stands down, so the bytes are compressed once.
    /// </summary>
    [VerifyTest]
    public async Task ADoubleRegistrationWrapsOnce()
    {
        var context = Context();

        await Run(context, Writes(Json), Filter(), Filter(favor: CompressionType.Br));

        Assert.Equal("gzip", Encoding_(context));
        Assert.Equal(Json, Decode(Transport(context), KnownEncoding.GZip));
    }

    // ---------------------------------------------------------------- the minimum

    private static void AssertCompressed(IExecutionContext context, string body)
    {
        Assert.Equal("gzip", Encoding_(context));
        Assert.Equal("Accept-Encoding", context.Response.Headers[KnownHeaders.Vary].ToString());
        Assert.True(LooksGzip(Transport(context)));
        Assert.Equal(body, Decode(Transport(context), KnownEncoding.GZip));
    }

    /// <summary>
    /// Sent plain because of its size, and still varying: a larger body at the same URL is
    /// compressed.
    /// </summary>
    private static void AssertTooSmall(IExecutionContext context, string body)
    {
        Assert.False(context.Response.Headers.ContainsKey(KnownHeaders.ContentEncoding));
        Assert.Equal("Accept-Encoding", context.Response.Headers[KnownHeaders.Vary].ToString());
        Assert.Equal(body, Encoding.UTF8.GetString(Transport(context)));
    }

    [VerifyTest]
    public async Task AThirteenByteBodyGoesOutAsThirteenBytes()
    {
        var context = Context();

        await Run(context, Writes(SmallJson), Filter());

        AssertTooSmall(context, SmallJson);
        Assert.Equal(13, Transport(context).Length);
    }

    [VerifyTest]
    [Row(999, false)]
    [Row(1_000, true)]
    [Row(1_001, true)]
    [Row(2_000, true)]
    public async Task TheMinimumIsTheSmallestSizeCompressed(int length, bool compressed)
    {
        var context = Context();
        var body = JsonOf(length);

        await Run(context, Writes(body), Filter());

        if (compressed)
        {
            AssertCompressed(context, body);
        }
        else
        {
            AssertTooSmall(context, body);
        }
    }

    [VerifyTest]
    [Row(500, 499, false)]
    [Row(500, 500, true)]
    [Row(0, 13, true)]
    public async Task TheConfigurationSetsTheMinimum(long minimum, int length, bool compressed)
    {
        var context = Context();
        var body = JsonOf(length);
        var configuration = new CompressionConfiguration { MinimumResponseBytes = minimum };

        await Run(context, Writes(body), Filter(configuration: configuration));

        if (compressed)
        {
            AssertCompressed(context, body);
        }
        else
        {
            AssertTooSmall(context, body);
        }
    }

    /// <summary>
    /// The bytes are the ones the handler described, so everything it said about them stands.
    /// </summary>
    [VerifyTest]
    public async Task ABodyBelowTheMinimumKeepsItsValidatorItsLengthAndItsBinaryMark()
    {
        var context = Context();

        await Run(
            context,
            async chain =>
            {
                chain.Context.Response.Headers[KnownHeaders.ETag] = "\"abc\"";
                chain.Context.Response.Headers[KnownHeaders.ContentLength] = "13";

                await Writes(SmallJson)(chain);
            },
            Filter()
        );

        AssertTooSmall(context, SmallJson);
        Assert.Equal("\"abc\"", context.Response.Headers[KnownHeaders.ETag].ToString());
        Assert.Equal("13", context.Response.Headers[KnownHeaders.ContentLength].ToString());
        Assert.False(context.Response.IsBinary);
    }

    /// <summary>
    /// A length the response states is the size of the whole body, and the first write is only a
    /// part of it. One that is not a length says nothing, so the first write is measured.
    /// </summary>
    [VerifyTest]
    [Row("1000", true)]
    [Row("999", false)]
    [Row("not a length", false)]
    [Row("-1", false)]
    public async Task AStatedContentLengthIsComparedInsteadOfTheFirstWrite(
        string contentLength,
        bool compressed
    )
    {
        var context = Context();
        var body = JsonOf(1_000);

        await Run(
            context,
            async chain =>
            {
                var response = chain.Context.Response;
                var bytes = Encoding.UTF8.GetBytes(body);

                response.ContentType = "application/json";
                response.Headers[KnownHeaders.ContentLength] = contentLength;

                await response.Body.WriteAsync(bytes.AsMemory(0, 10));
                await response.Body.WriteAsync(bytes.AsMemory(10));
            },
            Filter()
        );

        if (compressed)
        {
            AssertCompressed(context, body);
        }
        else
        {
            AssertTooSmall(context, body);
        }
    }

    [VerifyTest]
    public async Task AStatedLengthBelowTheMinimumOutranksALargeFirstWrite()
    {
        var context = Context();

        await Run(
            context,
            async chain =>
            {
                chain.Context.Response.Headers[KnownHeaders.ContentLength] = "999";

                await Writes(Json)(chain);
            },
            Filter()
        );

        AssertTooSmall(context, Json);
    }

    /// <summary>
    /// Nothing is held back to be measured, so the first piece decides for all of them.
    /// </summary>
    [VerifyTest]
    public async Task AHandlerWritingSmallPiecesIsNotCompressedWhateverTheTotal()
    {
        var context = Context();

        await Run(
            context,
            async chain =>
            {
                chain.Context.Response.ContentType = "application/json";

                foreach (var piece in Encoding.UTF8.GetBytes(Json).Chunk(100))
                {
                    await chain.Context.Response.Body.WriteAsync(piece);
                }
            },
            Filter()
        );

        AssertTooSmall(context, Json);
    }

    /// <summary>
    /// Each way to write nothing, ahead of the body. None of them is the size of the body.
    /// </summary>
    [VerifyTest]
    [Row(2_000, true)]
    [Row(13, false)]
    public async Task AnEmptyWriteBeforeTheBodyDecidesNothing(int length, bool compressed)
    {
        var context = Context();
        var body = JsonOf(length);

        await Run(
            context,
            async chain =>
            {
                var response = chain.Context.Response;

                response.ContentType = "application/json";

                response.Body.Write([], 0, 0);
                response.Body.Write(ReadOnlySpan<byte>.Empty);
                await response.Body.WriteAsync([], 0, 0);
                await response.Body.WriteAsync(ReadOnlyMemory<byte>.Empty);

                await Writes(body)(chain);
            },
            Filter()
        );

        if (compressed)
        {
            AssertCompressed(context, body);
        }
        else
        {
            AssertTooSmall(context, body);
        }
    }

    /// <summary>
    /// A flush sends the headers, so an empty write ahead of it is decided there, as it was before
    /// there was a minimum.
    /// </summary>
    [VerifyTest]
    public async Task AnEmptyWriteIsDecidedByTheFlushThatFollowsIt()
    {
        var plain = Context();
        var everySize = Context();
        var varied = new List<bool>();

        Func<IExecutionChain, Task> handler = async chain =>
        {
            var response = chain.Context.Response;

            response.ContentType = "application/json";

            await response.Body.WriteAsync(ReadOnlyMemory<byte>.Empty);
            await response.Body.FlushAsync();

            varied.Add(response.Headers.ContainsKey(KnownHeaders.Vary));

            await Writes(Json)(chain);
        };

        await Run(plain, handler, Filter());
        await Run(everySize, handler, Filter(configuration: EverySize()));

        Assert.Equal([true, true], varied);
        AssertTooSmall(plain, Json);
        AssertCompressed(everySize, Json);
    }

    [VerifyTest]
    public async Task AnEmptyBodyIsSentEmptyAndVaries()
    {
        var context = Context();

        await Run(context, Writes(""), Filter());

        AssertTooSmall(context, "");
    }

    [VerifyTest]
    public async Task AStreamTheHandlerReturnedIsCompressedWhateverItsFirstWrite()
    {
        var context = Context();

        await Run(
            context,
            Writes(SmallJson, value: new MemoryStream(Encoding.UTF8.GetBytes(SmallJson))),
            Filter()
        );

        AssertCompressed(context, SmallJson);
    }

    [VerifyTest]
    public async Task APredicateThatSaysToCompressOutranksTheMinimum()
    {
        var context = Context();
        var predicate = new Predicate(answer: true);

        await Run(context, Writes(SmallJson, value: new object()), Filter(predicate));

        AssertCompressed(context, SmallJson);
        Assert.Single(predicate.Seen);
    }

    /// <summary>
    /// The hit has no handler value, so the predicate that compressed the miss is not asked and
    /// the size decides. The hit carries the entry's strong tag, because its bytes are the entry's.
    /// </summary>
    [VerifyTest]
    public async Task ACacheHitBelowTheMinimumIsServedPlain()
    {
        var (services, _) = Caching();
        var predicate = new Predicate(answer: true);
        var miss = Context(services: services);
        var hit = Context(services: services);

        await Run(miss, Writes(SmallJson, value: new object()), Filter(predicate), Cache());
        await Run(hit, Writes(SmallJson, value: new object()), Filter(predicate), Cache());

        AssertCompressed(miss, SmallJson);
        AssertTooSmall(hit, SmallJson);
        Assert.StartsWith("\"", hit.Response.Headers[KnownHeaders.ETag].ToString());
        Assert.Single(predicate.Seen);
    }

    // ---------------------------------------------------------------- the cache

    private sealed class FixedKey : ICacheKeyProvider
    {
        public static ICacheKeyProvider Create(string[] values) => new FixedKey();

        public ValueTask<string?> Key(IExecutionContext context) => new("fixed");
    }

    private sealed class RecordingStore : IResponseCacheStore
    {
        private readonly Dictionary<string, CachedResponse> _entries = new(StringComparer.Ordinal);

        public List<CachedResponse> Stored { get; } = [];

        public ValueTask<CachedResponse?> Get(string key, CancellationToken cancellationToken) =>
            new(_entries.TryGetValue(key, out var entry) ? entry : null);

        public ValueTask Set(
            string key,
            CachedResponse response,
            TimeSpan duration,
            CancellationToken cancellationToken
        )
        {
            _entries[key] = response;
            Stored.Add(response);

            return default;
        }

        public ValueTask EvictByTag(string tag, CancellationToken cancellationToken) => default;
    }

    private static (IServiceProvider Services, RecordingStore Store) Caching()
    {
        var store = new RecordingStore();
        var services = new ServiceCollection();

        services.AddSingleton<IResponseCacheStore>(store);

        return (services.BuildServiceProvider(), store);
    }

    private static ResponseCacheFilter Cache() =>
        new([FixedKey.Create([])], "GET /pets", duration: 60);

    /// <summary>
    /// The cache filter buffers the body inside the compression wrapper, so what it stores is the
    /// identity bytes and the coding header the wrapper wrote while the buffer was copied out is
    /// not part of the entry.
    /// </summary>
    [VerifyTest]
    public async Task TheStoredEntryHoldsIdentityBytesAndNoCodingHeader()
    {
        var (services, store) = Caching();
        var context = Context(services: services);

        await Run(context, Writes(Json), Filter(), Cache());

        var entry = Assert.Single(store.Stored);

        Assert.Equal(Json, Encoding.UTF8.GetString(entry.Body));
        Assert.DoesNotContain(entry.Headers, header => header.Key == KnownHeaders.ContentEncoding);
        Assert.Equal("gzip", Encoding_(context));
        Assert.Equal(Json, Decode(Transport(context), KnownEncoding.GZip));
    }

    [VerifyTest]
    public async Task AHitIsCompressedOnTheWayOut()
    {
        var (services, _) = Caching();
        var handled = 0;

        var miss = Context(services: services);
        var hit = Context(services: services);

        Func<IExecutionChain, Task> handler = async chain =>
        {
            handled++;

            await Writes(Json)(chain);
        };

        await Run(miss, handler, Filter(), Cache());
        await Run(hit, handler, Filter(), Cache());

        Assert.Equal(1, handled);
        Assert.Equal("gzip", Encoding_(hit));
        Assert.Equal(Json, Decode(Transport(hit), KnownEncoding.GZip));
    }

    /// <summary>
    /// The entry was taken before a compressed miss was encoded, so the plain hit carries the
    /// entry's strong tag. It still varies on <c>Accept-Encoding</c>, like the plain miss would.
    /// </summary>
    [VerifyTest]
    public async Task AHitToAClientAcceptingNothingIsServedPlain()
    {
        var (services, _) = Caching();
        var miss = Context(services: services);
        var hit = Context(acceptEncoding: null, services: services);

        await Run(miss, Writes(Json), Filter(), Cache());
        await Run(hit, Writes(Json), Filter(), Cache());

        Assert.Equal("", Encoding_(hit));
        Assert.Equal(Json, Encoding.UTF8.GetString(Transport(hit)));
        Assert.StartsWith("W/", miss.Response.Headers[KnownHeaders.ETag].ToString());
        Assert.StartsWith("\"", hit.Response.Headers[KnownHeaders.ETag].ToString());
        Assert.Equal("Accept-Encoding", hit.Response.Headers[KnownHeaders.Vary].ToString());
    }

    /// <summary>
    /// The miss was decided by the predicate. The hit has no handler value, so it is decided by
    /// the media-type rule - which is the documented behaviour, not an accident.
    /// </summary>
    [VerifyTest]
    public async Task APredicateIsNotConsultedOnAHit()
    {
        var (services, _) = Caching();
        var predicate = new Predicate(answer: true);
        var miss = Context(services: services);
        var hit = Context(services: services);

        await Run(miss, Writes(Json, value: new object()), Filter(predicate), Cache());
        await Run(hit, Writes(Json, value: new object()), Filter(predicate), Cache());

        Assert.Single(predicate.Seen);
        Assert.Equal("gzip", Encoding_(hit));
    }

    // ---------------------------------------------------------------- streams

    private sealed class FlushRecordingStream : MemoryStream
    {
        public List<long> FlushedAt { get; } = [];

        public TaskCompletionSource FirstFlush { get; } =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override Task FlushAsync(CancellationToken cancellationToken)
        {
            FlushedAt.Add(Length);
            FirstFlush.TrySetResult();

            return base.FlushAsync(cancellationToken);
        }
    }

    private static IExecutionContext StreamingContext(
        FlushRecordingStream transport,
        IServiceProvider? services = null
    )
    {
        var headers = new Dictionary<string, StringValues>
        {
            [KnownHeaders.AcceptEncoding] = Browser,
        };
        // No Accept, as a client that takes the stream sends: a stream refuses one naming only
        // other types.
        var request = new TestExecutionRequest(
            "GET",
            "/feed",
            null,
            new SimpleQueryStringCollection(new Dictionary<string, string>())
        )
        {
            Headers = headers,
        };
        var provider = services ?? new ServiceCollection().BuildServiceProvider();

        return new TestExecutionContext(
            provider,
            provider,
            Substitute.For<IKnownServices>(),
            request,
            new TestExecutionResponse(transport),
            CancellationToken.None
        )
        {
            HandlerInfo = new ExecutionRequestHandlerInfo(
                "/feed",
                "GET",
                typeof(ResponseCompressionFilterTests),
                "Feed",
                streamsResponse: true
            ),
        };
    }

    private static AsyncEnumerableIoFilter<string> Streaming() =>
        new(
            _ => Task.FromResult(EmptyParameters.Instance),
            context =>
                JsonSerializer.SerializeAsync(
                    context.Response.Body,
                    context.Response.ResponseValue
                ),
            headerActions: null
        );

    private static async IAsyncEnumerable<string> Items(Task gate)
    {
        yield return "first";

        await gate;

        yield return "second";
    }

    private static string DecodeLeniently(byte[] bytes)
    {
        using var input = new MemoryStream(bytes);
        using var gzip = new GZipStream(input, CompressionMode.Decompress);
        var output = new MemoryStream();
        var buffer = new byte[256];

        try
        {
            int read;

            while ((read = gzip.Read(buffer, 0, buffer.Length)) > 0)
            {
                output.Write(buffer, 0, read);
            }
        }
        catch (IOException)
        {
            // A member cut off mid-stream still yields everything before the cut.
        }

        return Encoding.UTF8.GetString(output.ToArray());
    }

    /// <summary>
    /// What the streaming plan deferred as a different change. The filter flushes the body after
    /// every item, a flush on the wrapper is a sync flush on the encoder, and so the stream is one
    /// gzip member whose first item a reader has before the second is produced.
    /// </summary>
    [VerifyTest]
    public async Task AnNdjsonStreamIsOneMemberDeliveredItemByItem(
        CancellationToken cancellationToken
    )
    {
        var transport = new FlushRecordingStream();
        var context = StreamingContext(transport);
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var run = Run(
            context,
            chain =>
            {
                chain.Context.Response.ResponseValue = Items(gate.Task);

                return Task.CompletedTask;
            },
            Filter(),
            Streaming()
        );

        await transport.FirstFlush.Task.WaitAsync(TimeSpan.FromSeconds(10), cancellationToken);

        var afterFirst = transport.ToArray();

        gate.SetResult();

        await run;

        Assert.Equal("application/x-ndjson", context.Response.ContentType);
        Assert.Equal("gzip", Encoding_(context));
        Assert.Contains("\"first\"", DecodeLeniently(afterFirst));
        Assert.DoesNotContain("\"second\"", DecodeLeniently(afterFirst));

        var whole = Decode(transport.ToArray(), KnownEncoding.GZip);

        Assert.Equal("\"first\"\n\"second\"\n", whole);
        Assert.Equal(1, CountMembers(transport.ToArray()));
    }

    /// <summary>
    /// The hit runs under the same handler info as the live stream, so it is exempt from the
    /// minimum too, although the stored body is replayed in one small write.
    /// </summary>
    [VerifyTest]
    public async Task ACacheHitForAStreamingHandlerIsCompressedAtAnySize()
    {
        var (services, store) = Caching();
        var handled = 0;
        var miss = StreamingContext(new FlushRecordingStream(), services);
        var hit = StreamingContext(new FlushRecordingStream(), services);

        Func<IExecutionChain, Task> handler = chain =>
        {
            handled++;
            chain.Context.Response.ResponseValue = Items(Task.CompletedTask);

            return Task.CompletedTask;
        };

        await Run(miss, handler, Filter(), Cache(), Streaming());
        await Run(hit, handler, Filter(), Cache(), Streaming());

        const string body = "\"first\"\n\"second\"\n";

        Assert.Equal(1, handled);
        Assert.Equal(body, Encoding.UTF8.GetString(Assert.Single(store.Stored).Body));
        AssertCompressed(miss, body);
        AssertCompressed(hit, body);
    }

    /// <summary>
    /// Every gzip member opens with the same magic and method byte. Concatenated members - what
    /// compressing per item produced - would show it more than once.
    /// </summary>
    private static int CountMembers(byte[] bytes)
    {
        var count = 0;

        for (var i = 0; i + 2 < bytes.Length; i++)
        {
            if (bytes[i] == 0x1f && bytes[i + 1] == 0x8b && bytes[i + 2] == 0x08)
            {
                count++;
            }
        }

        return count;
    }

    [VerifyTest]
    public async Task AnEventStreamIsPassedThrough()
    {
        var transport = new FlushRecordingStream();
        var context = StreamingContext(transport);
        var filter = new AsyncEnumerableIoFilter<string>(
            _ => Task.FromResult(EmptyParameters.Instance),
            c => JsonSerializer.SerializeAsync(c.Response.Body, c.Response.ResponseValue),
            headerActions: null,
            framing: SseFraming.Instance
        );

        await Run(
            context,
            chain =>
            {
                chain.Context.Response.ResponseValue = Items(Task.CompletedTask);

                return Task.CompletedTask;
            },
            Filter(),
            filter
        );

        Assert.Equal("text/event-stream", context.Response.ContentType);
        Assert.Equal("", Encoding_(context));
        Assert.Contains("\"first\"", Encoding.UTF8.GetString(transport.ToArray()));
    }
}
