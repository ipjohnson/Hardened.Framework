using Hardened.Web.Runtime.Compression;
using Xunit;

namespace Hardened.Web.Runtime.Tests.Compression;

/// <summary>
/// The default media-type rule, and the pattern language it is written in.
/// </summary>
public class CompressionConfigurationTests
{
    private static readonly CompressionConfiguration Defaults = new();

    [VerifyTest]
    [Row("application/json")]
    [Row("application/json; charset=utf-8")]
    [Row("APPLICATION/JSON")]
    [Row("application/problem+json")]
    [Row("application/vnd.api+json")]
    [Row("application/xml")]
    [Row("application/atom+xml")]
    [Row("application/javascript")]
    [Row("application/x-ndjson")]
    [Row("image/svg+xml")]
    [Row("text/plain")]
    [Row("text/html; charset=utf-8")]
    [Row("text/css")]
    [Row("text/xml")]
    public void TheDefaultRuleCompressesTextLikeTypes(string contentType)
    {
        Assert.True(Defaults.Compresses(contentType));
    }

    /// <summary>
    /// Event streams are under <c>text/*</c> and excluded by name, and a binary type is not text
    /// however it is spelled. A missing content type is nothing to reason about and is left alone.
    /// </summary>
    [VerifyTest]
    [Row("text/event-stream")]
    [Row("text/event-stream; charset=utf-8")]
    [Row("image/png")]
    [Row("application/octet-stream")]
    [Row("application/zip")]
    [Row("application/gzip")]
    [Row("video/mp4")]
    [Row("")]
    [Row(null)]
    [Row("nonsense")]
    public void TheDefaultRuleLeavesTheRestAlone(string? contentType)
    {
        Assert.False(Defaults.Compresses(contentType));
    }

    [VerifyTest]
    public void ATypeAddedToTheListIsCompressed()
    {
        var configuration = new CompressionConfiguration();

        configuration.MediaTypes.Add("application/wasm");

        Assert.True(configuration.Compresses("application/wasm"));
    }

    [VerifyTest]
    public void AnExclusionBeatsAPatternThatAdmitsIt()
    {
        var configuration = new CompressionConfiguration();

        configuration.ExcludedMediaTypes.Add("text/csv");

        Assert.False(configuration.Compresses("text/csv"));
        Assert.True(configuration.Compresses("text/plain"));
    }

    [VerifyTest]
    public void AWildcardTypeMatchesAnything()
    {
        var configuration = new CompressionConfiguration { MediaTypes = ["*/*"] };

        Assert.True(configuration.Compresses("application/octet-stream"));
    }

    [VerifyTest]
    public void ASuffixPatternMatchesTheSuffixOnly()
    {
        var configuration = new CompressionConfiguration { MediaTypes = ["application/*+json"] };

        Assert.True(configuration.Compresses("application/hal+json"));
        Assert.False(configuration.Compresses("application/json"));
        Assert.False(configuration.Compresses("text/vnd.something+json"));
    }

    [VerifyTest]
    public void APatternWithoutASlashMatchesNothing()
    {
        var configuration = new CompressionConfiguration { MediaTypes = ["json"] };

        Assert.False(configuration.Compresses("application/json"));
    }

    /// <summary>
    /// The interface is the read-only view the filters see; the class is what an amender edits.
    /// Both name the same lists.
    /// </summary>
    [VerifyTest]
    public void TheInterfaceReadsTheSameListsTheClassEdits()
    {
        var configuration = new CompressionConfiguration();
        ICompressionConfiguration view = configuration;

        configuration.MediaTypes.Add("application/wasm");
        configuration.ExcludedMediaTypes.Add("text/csv");
        configuration.Encodings.Remove("br");

        Assert.Contains("application/wasm", view.MediaTypes);
        Assert.Contains("text/csv", view.ExcludedMediaTypes);
        Assert.Equal(["gzip"], view.Encodings);
    }

    [VerifyTest]
    public void TheDefaultsAreGzipThenBrotliAtTheFastestLevel()
    {
        Assert.Equal(["gzip", "br"], Defaults.Encodings);
        Assert.Equal(System.IO.Compression.CompressionLevel.Fastest, Defaults.Level);
        Assert.Equal(30_000_000, Defaults.MaxDecompressedRequestBytes);
        Assert.Equal(1_000, Defaults.MinimumResponseBytes);
    }

    /// <summary>
    /// What an implementation written before the member existed answers: every size is compressed,
    /// as it was.
    /// </summary>
    [VerifyTest]
    public void AConfigurationThatDoesNotStateAMinimumHasNone()
    {
        ICompressionConfiguration configuration = new WithoutAMinimum();

        Assert.Equal(0, configuration.MinimumResponseBytes);
    }

    private sealed class WithoutAMinimum : ICompressionConfiguration
    {
        public IReadOnlyList<string> Encodings => ["gzip"];

        public System.IO.Compression.CompressionLevel Level =>
            System.IO.Compression.CompressionLevel.Fastest;

        public IReadOnlyList<string> MediaTypes => ["*/*"];

        public IReadOnlyList<string> ExcludedMediaTypes => [];

        public long MaxDecompressedRequestBytes => 1;

        public bool Compresses(string? contentType) => true;
    }
}
