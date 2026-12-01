using System.Text;
using Hardened.Requests.Runtime.Paths;
using Xunit;

namespace Hardened.Requests.Runtime.Tests.Paths;

/// <summary>
/// The rule a host decodes a raw request path by, held to what Kestrel 8.0.31 answered over a
/// socket. <c>EncodedPathOverASocketTests</c> is the half that says the table is still Kestrel's.
/// </summary>
public class PathDecoderTests
{
    [Theory]
    [InlineData("/echo/a%2Fb", "/echo/a%2Fb")]
    [InlineData("/echo/a%2fb", "/echo/a%2fb")]
    [InlineData("/echo/a%252Fb", "/echo/a%2Fb")]
    [InlineData("/echo/a%25b", "/echo/a%b")]
    [InlineData("/echo/caf%C3%A9", "/echo/café")]
    [InlineData("/echo/caf%c3%a9", "/echo/café")]
    [InlineData("/echo/%20", "/echo/ ")]
    [InlineData("/echo/a%5Cb", "/echo/a\\b")]
    [InlineData("/echo/a%3Fb", "/echo/a?b")]
    [InlineData("/echo/a%23b", "/echo/a#b")]
    [InlineData("/echo/a+b", "/echo/a+b")]
    [InlineData("/echo/a%zz", "/echo/a%zz")]
    [InlineData("/echo/a%", "/echo/a%")]
    [InlineData("/echo/a%2", "/echo/a%2")]
    [InlineData("/echo/%FF", "/echo/%FF")]
    public void Decode_FollowsKestrel(string raw, string expected)
    {
        Assert.Equal(expected, PathDecoder.Decode(raw));
    }

    /// <summary>
    /// A sequence that is not valid UTF-8 is copied as written up to the escape that broke it, and
    /// decoding resumes at that escape - Kestrel's <c>UrlDecoder</c>, case by case.
    /// </summary>
    [Theory]
    [InlineData("/caf%C3%28", "/caf%C3(")]
    [InlineData("/caf%C3", "/caf%C3")]
    [InlineData("/%E2%82", "/%E2%82")]
    [InlineData("/%E2%82%AC", "/€")]
    [InlineData("/%A9", "/%A9")]
    [InlineData("/%C0%AF", "/%C0%AF")]
    [InlineData("/%ED%A0%80", "/%ED%A0%80")]
    [InlineData("/%F4%90%80%80", "/%F4%90%80%80")]
    [InlineData("/%F0%9F%98%80", "/\U0001F600")]
    [InlineData("/%C3%2F", "/%C3%2F")]
    [InlineData("/%%41", "/%A")]
    public void Decode_LeavesAnInvalidSequenceAsWritten(string raw, string expected)
    {
        Assert.Equal(expected, PathDecoder.Decode(raw));
    }

    /// <summary>
    /// What the test harness's own decoder did before this one: it handed the bytes to
    /// <see cref="Encoding.UTF8"/>, which writes U+FFFD where Kestrel leaves the escape.
    /// </summary>
    [Fact]
    public void Decode_DoesNotReplaceAnInvalidByteTheWayEncodingUtf8Does()
    {
        Assert.Equal("�", Encoding.UTF8.GetString(new byte[] { 0xFF }));
        Assert.Equal("/echo/%FF", PathDecoder.Decode("/echo/%FF"));
    }

    [Theory]
    [InlineData("/echo/a%252Fb", "/echo/a%252Fb")]
    [InlineData("/echo/a%25b", "/echo/a%25b")]
    [InlineData("/echo/a%2Fb", "/echo/a%2Fb")]
    [InlineData("/echo/%25%C3%A9%2f", "/echo/%25é%2f")]
    [InlineData("/echo/caf%C3%A9", "/echo/café")]
    [InlineData("/echo/a%3Fb", "/echo/a?b")]
    [InlineData("/echo/%FF", "/echo/%FF")]
    public void DecodeLeavingPercentEncoded_LeavesTheSeparatorAndThePercentEncoded(
        string raw,
        string expected
    )
    {
        Assert.Equal(expected, PathDecoder.DecodeLeavingPercentEncoded(raw));
    }

    /// <summary>
    /// The two forms are one walk, so they differ only where a <c>%25</c> is.
    /// </summary>
    [Theory]
    [InlineData("/echo/caf%C3%A9/%20/a%2Fb")]
    [InlineData("/echo/%FF%C3%28%E2%82")]
    [InlineData("/echo/a%zz/a%/a%2")]
    public void TheTwoFormsAgreeWithoutAnEscapedPercent(string raw)
    {
        Assert.Equal(PathDecoder.Decode(raw), PathDecoder.DecodeLeavingPercentEncoded(raw));
    }

    [Fact]
    public void APathWithNoPercentIsReturnedWithoutAllocating()
    {
        var path = "/echo/a/b+c";

        PathDecoder.Decode(path);
        PathDecoder.DecodeLeavingPercentEncoded(path);

        var before = GC.GetAllocatedBytesForCurrentThread();
        var decoded = PathDecoder.Decode(path);
        var kept = PathDecoder.DecodeLeavingPercentEncoded(path);
        var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        Assert.Equal(0, allocated);
        Assert.Same(path, decoded);
        Assert.Same(path, kept);
    }

    [Theory]
    [InlineData("/echo/a%zz")]
    [InlineData("/echo/a%2Fb")]
    [InlineData("/echo/%FF")]
    public void APathInWhichNothingDecodesIsReturnedAsTheSameInstance(string path)
    {
        Assert.Same(path, PathDecoder.Decode(path));
    }

    /// <summary>Longer than the stack buffer, so the walk writes into a rented array.</summary>
    [Fact]
    public void ALongPathDecodes()
    {
        var segment = string.Concat(Enumerable.Repeat("caf%C3%A9%2F", 60));
        var expected = string.Concat(Enumerable.Repeat("café%2F", 60));

        Assert.Equal("/" + expected, PathDecoder.Decode("/" + segment));
    }

    /// <summary>
    /// The two things Kestrel does and this does not: refuse a NUL with 400, and remove dot
    /// segments.
    /// </summary>
    [Theory]
    [InlineData("/echo/a%00b", "/echo/a\0b")]
    [InlineData("/echo/a/../b%2Fc", "/echo/a/../b%2Fc")]
    [InlineData("/echo/%2E%2E/b", "/echo/../b")]
    [InlineData("/echo//b", "/echo//b")]
    public void NeitherANulNorADotSegmentIsTreatedSpecially(string raw, string expected)
    {
        Assert.Equal(expected, PathDecoder.Decode(raw));
    }
}
