using System.Net;
using System.Net.Sockets;
using System.Text;
using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Middleware;
using Hardened.Shared.Runtime.Application;
using Hardened.Web.Runtime.Responses;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Xunit;

namespace Hardened.Web.Kestrel.Runtime.Tests;

/// <summary>
/// What Kestrel hands the pipeline for a percent-encoded path, measured over a real socket.
/// </summary>
/// <remarks>
/// <para>
/// The SU-07 probe from the 0.18 trial, kept as a test. <c>PathDecoder</c> in
/// <c>Hardened.Requests.Runtime</c> documents this table and the harness decodes its paths by it,
/// and <c>PipelineHttpMessageHandlerTests</c> holds the in-process transport to the same rows; this is
/// the half that says the table is still Kestrel's. A row here that moves is a Kestrel change the
/// harness has to follow.
/// </para>
/// <para>
/// A raw socket rather than an <see cref="HttpClient"/>, because <see cref="Uri"/> will not carry
/// every row - <c>a%zz</c> is not a URI - and the point is what the server does with the bytes a
/// client actually sends. In the shape <c>ResponseCacheOverASocketTests</c> added: no routing, one
/// terminal filter that echoes the path it was given.
/// </para>
/// </remarks>
public class EncodedPathOverASocketTests
{
    [Theory]
    [InlineData("/echo/path/%20", "/echo/path/ ")]
    [InlineData("/echo/path/caf%C3%A9", "/echo/path/café")]
    [InlineData("/echo/path/caf%c3%a9", "/echo/path/café")]
    [InlineData("/echo/path/a%5Cb", "/echo/path/a\\b")]
    [InlineData("/echo/path/a%25b", "/echo/path/a%b")]
    [InlineData("/echo/path/a%2Fb", "/echo/path/a%2Fb")]
    [InlineData("/echo/path/a%2fb", "/echo/path/a%2fb")]
    [InlineData("/echo/path/a%252Fb", "/echo/path/a%2Fb")]
    [InlineData("/echo/path/a%3Fb", "/echo/path/a?b")]
    [InlineData("/echo/path/a%23b", "/echo/path/a#b")]
    [InlineData("/echo/path/%FF", "/echo/path/%FF")]
    [InlineData("/echo/path/a+b", "/echo/path/a+b")]
    [InlineData("/echo/path/a%zz", "/echo/path/a%zz")]
    [InlineData("/echo/path/a%", "/echo/path/a%")]
    [InlineData("/echo/path/a%2", "/echo/path/a%2")]
    public async Task KestrelDecodesThePathByTheTableTheHarnessUses(string sent, string expected)
    {
        await using var harness = await Harness.Start(TestContext.Current.CancellationToken);

        var (path, _) = await harness.Probe("GET", sent, TestContext.Current.CancellationToken);

        Assert.Equal(expected, path);
    }

    /// <summary>
    /// The transport answers the request line's target, query removed and nothing decoded. Both
    /// rows reach the pipeline with the same <c>Path</c>, and this is what tells them apart.
    /// </summary>
    [Theory]
    [InlineData("/echo/path/a%2Fb", "/echo/path/a%2Fb")]
    [InlineData("/echo/path/a%252Fb?page=2", "/echo/path/a%252Fb")]
    [InlineData("/echo/path/caf%C3%A9", "/echo/path/caf%C3%A9")]
    public async Task TheTransportAnswersTheTargetAsSent(string sent, string expected)
    {
        await using var harness = await Harness.Start(TestContext.Current.CancellationToken);

        var (_, target) = await harness.Probe("GET", sent, TestContext.Current.CancellationToken);

        Assert.Equal(expected, target);
    }

    /// <summary>
    /// The two targets that are not a path. Routing compares the target, decoded, with the path
    /// before it reads a token from it, and neither of these survives the comparison.
    /// </summary>
    [Fact]
    public async Task ATargetThatIsNotAPathIsAnsweredAsSent()
    {
        await using var harness = await Harness.Start(TestContext.Current.CancellationToken);

        var (asteriskPath, asterisk) = await harness.Probe(
            "OPTIONS",
            "*",
            TestContext.Current.CancellationToken
        );

        Assert.Equal("*", asterisk);
        Assert.NotEqual("*", asteriskPath);

        var (absolutePath, absolute) = await harness.Probe(
            "GET",
            $"http://{harness.Host}/echo/path/a%2Fb?x",
            TestContext.Current.CancellationToken
        );

        // Kestrel decodes %2F as well in an absolute-form target, so the path already has the
        // separator and there is nothing for routing to re-read.
        Assert.Equal($"http://{harness.Host}/echo/path/a%2Fb", absolute);
        Assert.Equal("/echo/path/a/b", absolutePath);
    }

    /// <summary>
    /// Kestrel with one filter that answers the request path as the body, on a port the OS picked.
    /// </summary>
    private sealed class Harness : IAsyncDisposable
    {
        private readonly HardenedKestrelApplication _app;

        private Harness(HardenedKestrelApplication app)
        {
            _app = app;
        }

        public static async Task<Harness> Start(CancellationToken cancellationToken)
        {
            var services = new ServiceCollection();

            services.AddLogging(builder => builder.SetMinimumLevel(LogLevel.Warning));
            services.AddTransient<IHardenedEnvironment>(_ => new EnvironmentImpl("test"));

            new KestrelRuntime().PopulateServiceCollection(services);

            var app = HardenedKestrelApplication.Create(
                services,
                kestrel => kestrel.Listen(IPAddress.Loopback, 0)
            );

            app.Services.GetRequiredService<IMiddlewareService>().Use(_ => new EchoPath());

            await app.StartAsync(cancellationToken);

            return new Harness(app);
        }

        /// <summary>The host and port the server bound.</summary>
        public string Host => new Uri(_app.Addresses.First()).Authority;

        /// <summary>
        /// One request line, written as-is, and the path and request target the pipeline saw.
        /// </summary>
        public async Task<(string Path, string Target)> Probe(
            string method,
            string target,
            CancellationToken cancellationToken
        )
        {
            var body = await Send(method, target, cancellationToken);
            var separator = body.IndexOf('\n');

            return (body.Substring(0, separator), body.Substring(separator + 1));
        }

        private async Task<string> Send(
            string method,
            string path,
            CancellationToken cancellationToken
        )
        {
            var address = new Uri(_app.Addresses.First());

            using var socket = new TcpClient();

            await socket.ConnectAsync(address.Host, address.Port, cancellationToken);

            await using var stream = socket.GetStream();

            var request = Encoding.ASCII.GetBytes(
                $"{method} {path} HTTP/1.1\r\nHost: {address.Authority}\r\nConnection: close\r\n\r\n"
            );

            await stream.WriteAsync(request, cancellationToken);

            using var received = new MemoryStream();

            await stream.CopyToAsync(received, cancellationToken);

            var bytes = received.ToArray();
            var separator = IndexOf(bytes, "\r\n\r\n"u8, 0);

            Assert.True(separator > 0, "no response headers: " + Encoding.UTF8.GetString(bytes));

            var head = Encoding.ASCII.GetString(bytes, 0, separator);

            Assert.StartsWith("HTTP/1.1 200", head);

            // Chunked, since the filter declares no length: one chunk, its size line, then the
            // terminator. The size is in bytes, which is why this works on bytes rather than on
            // the decoded text - a multi-byte character is one character and more than one byte.
            var bodyStart = separator + 4;

            if (!head.Contains("Transfer-Encoding: chunked", StringComparison.OrdinalIgnoreCase))
            {
                return Encoding.UTF8.GetString(bytes, bodyStart, bytes.Length - bodyStart);
            }

            var sizeEnd = IndexOf(bytes, "\r\n"u8, bodyStart);
            var size = Convert.ToInt32(
                Encoding.ASCII.GetString(bytes, bodyStart, sizeEnd - bodyStart),
                16
            );

            return Encoding.UTF8.GetString(bytes, sizeEnd + 2, size);
        }

        private static int IndexOf(byte[] haystack, ReadOnlySpan<byte> needle, int start)
        {
            var index = haystack.AsSpan(start).IndexOf(needle);

            return index < 0 ? -1 : start + index;
        }

        public ValueTask DisposeAsync() => _app.DisposeAsync();

        private sealed class EchoPath : IExecutionFilter
        {
            public async Task Execute(IExecutionChain chain)
            {
                var response = chain.Context.Response;

                response.Status = 200;
                response.ContentType = "text/plain; charset=utf-8";
                response.ShouldSerialize = false;

                var request = chain.Context.Request;
                var target = request.Transport.Get(KnownTransportKeys.RequestTargetPath);

                await response.Body.WriteAsync(
                    Encoding.UTF8.GetBytes(request.Path + "\n" + target),
                    chain.Context.CancellationToken
                );
            }
        }
    }
}
