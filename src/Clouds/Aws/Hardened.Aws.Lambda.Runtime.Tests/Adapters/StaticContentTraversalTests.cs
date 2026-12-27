using System.Security.Cryptography;
using Hardened.Aws.Lambda.Http;
using Hardened.Aws.Lambda.Runtime.Tests.Infrastructure;
using Hardened.Shared.Runtime.Collections;
using Hardened.Shared.Runtime.Utilities;
using Hardened.Web.StaticContent;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Xunit;

namespace Hardened.Aws.Lambda.Runtime.Tests.Adapters;

/// <summary>
/// A path whose <c>%2E%2E</c> segments the adapter decodes to <c>..</c>, handed to static content.
/// </summary>
/// <remarks>
/// Kestrel removes dot segments before the pipeline sees a path, and these front doors do not, so
/// <see cref="FileSystemContentSource"/> is what keeps a decoded <c>..</c> inside the root.
/// </remarks>
public sealed class StaticContentTraversalTests : IDisposable
{
    private readonly LambdaHttpAdapter _adapter = new();
    private readonly string _tempRoot;
    private readonly string _staticRoot;

    public StaticContentTraversalTests()
    {
        _tempRoot = Path.Combine(
            Path.GetTempPath(),
            "hardened-lambda-static-" + Guid.NewGuid().ToString("N")
        );
        _staticRoot = Path.Combine(_tempRoot, "wwwroot");
        Directory.CreateDirectory(Path.Combine(_staticRoot, "assets"));

        File.WriteAllText(Path.Combine(_staticRoot, "public.txt"), "public content");
        File.WriteAllText(Path.Combine(_tempRoot, "secret.txt"), "SECRET-CONTENT");
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_tempRoot, true);
        }
        catch (IOException) { }
    }

    public static IEnumerable<(string, string, bool)> Traversals()
    {
        string[] paths =
        [
            "/%2E%2E/secret.txt",
            "/%2e%2e/secret.txt",
            "/assets/%2E%2E/%2E%2E/secret.txt",
            "/%2E%2E/wwwroot/%2E%2E/secret.txt",
        ];

        foreach (var frontDoor in new[] { "function URL", "REST API", "load balancer", "1.0" })
        {
            foreach (var path in paths)
            {
                yield return (frontDoor, path, false);
                yield return (frontDoor, path, true);
            }
        }
    }

    /// <summary>
    /// With hidden files refused, <c>..</c> is refused as a hidden segment. With them served, the
    /// check that the resolved file is under the root refuses it.
    /// </summary>
    [VerifyTest]
    [RowSource(nameof(Traversals), DeterministicReplay = true)]
    public void ADecodedDotDotReadsNothingOutsideTheRoot(
        string frontDoor,
        string rawPath,
        bool serveHiddenFiles
    )
    {
        var path = PathOf(frontDoor, rawPath);

        Assert.Contains("..", path);
        Assert.Null(Source(serveHiddenFiles).Locate(path));
    }

    [VerifyTest]
    [Row("function URL")]
    [Row("REST API")]
    [Row("load balancer")]
    [Row("1.0")]
    public async Task AFileInsideTheRootIsServed(string frontDoor)
    {
        var source = Source(serveHiddenFiles: false);
        var location = source.Locate(PathOf(frontDoor, "/public%2Etxt"));

        Assert.NotNull(location);

        var entry = await source.Load(location.Value);

        Assert.NotNull(entry);
    }

    private string PathOf(string frontDoor, string rawPath)
    {
        var json = frontDoor switch
        {
            "function URL" => $$$"""
                {"version":"2.0","rawPath":"{{{rawPath}}}",
                 "requestContext":{"domainName":"abcdefgh.lambda-url.us-east-1.on.aws",
                   "http":{"method":"GET","path":"{{{rawPath}}}"}}
                }
                """,
            "REST API" => $$$"""
                {"httpMethod":"GET","path":"{{{rawPath}}}","requestContext":{"stage":"prod"}}
                """,
            "load balancer" => $$$"""
                {"requestContext":{"elb":{"targetGroupArn":"arn:aws:elasticloadbalancing:us-east-1:123:targetgroup/n/abc"}},
                 "httpMethod":"GET","path":"{{{rawPath}}}","headers":{}}
                """,
            _ => $$$"""
                {"version":"1.0","httpMethod":"GET","path":"/prod{{{rawPath}}}",
                 "requestContext":{"domainName":"abcdefgh.execute-api.us-east-1.amazonaws.com",
                   "stage":"prod"}}
                """,
        };

        return _adapter.CreateRequest(Payloads.Payload(json), TestLambdaContext.Instance).Path;
    }

    private FileSystemContentSource Source(bool serveHiddenFiles) =>
        new(
            Options.Create<IStaticContentConfiguration>(
                new StaticContentConfiguration
                {
                    Path = _staticRoot,
                    ServeHiddenFiles = serveHiddenFiles,
                    CompressTextContent = false,
                }
            ),
            new FileExtToMimeTypeHelper(),
            new GZipStaticContentCompressor(new MemoryStreamPool()),
            new ETagProvider(new ItemPool<SHA256>(SHA256.Create, _ => { }, hash => hash.Dispose())),
            NullLogger<FileSystemContentSource>.Instance
        );
}
