using Hardened.Web.Runtime.Responses;

namespace Hardened.IntegrationTests.WebApp.SUT.Tests.Controllers;

/// <summary>
/// A percent-encoded path, through the harness, answering what a socket answers.
/// </summary>
/// <remarks>
/// <para>
/// SU-07. <c>app.Get("/binding/path/%20")</c> reached the handler as the literal three characters
/// while the same request over Kestrel decoded to whitespace - so a test could pass here and the
/// application behave differently in production, which is the one thing a harness exists not to
/// do.
/// </para>
/// <para>
/// Every expectation below was measured against the Kestrel integration application over a real
/// socket rather than reasoned about: the plus that is not a space is a surprise. A token holding
/// <c>%2F</c> or <c>%25</c> is read from the request target rather than the path, and
/// <c>EncodedTokenTests</c> holds the socket hosts to the same rows.
/// </para>
/// </remarks>
public class EncodedPathTests
{
    private static async Task<string> Token(ITestWebApp app, string encoded)
    {
        var response = await app.Get("/binding/path/" + encoded);

        response.Assert.Ok();

        return response.Deserialize<string>();
    }

    [VerifyTest]
    public async Task AnEscapedSpaceReachesTheHandlerAsASpace(ITestWebApp app)
    {
        Assert.Equal(" ", await Token(app, "%20"));
    }

    [VerifyTest]
    public async Task AMultiByteCharacterIsDecodedWhole(ITestWebApp app)
    {
        Assert.Equal("café", await Token(app, "caf%C3%A9"));
    }

    [VerifyTest]
    public async Task AnEscapedPercentIsAPercent(ITestWebApp app)
    {
        Assert.Equal("a%b", await Token(app, "a%25b"));
    }

    /// <summary>
    /// A separator inside a token. The path keeps <c>%2F</c>, so the route still has one segment
    /// there, and the token is read from the request target as <c>a/b</c>.
    /// </summary>
    [VerifyTest]
    public async Task AnEscapedSeparatorIsASeparatorInTheToken(ITestWebApp app)
    {
        Assert.Equal("a/b", await Token(app, "a%2Fb"));
    }

    /// <summary>
    /// An escaped percent before <c>2F</c> is decoded once, to the escape it spells, and not a
    /// second time into a separator. The path holds <c>a%2Fb</c> for this and for the row above;
    /// the request target is what tells them apart.
    /// </summary>
    [VerifyTest]
    public async Task AnEscapedPercentIsDecodedOnlyOnce(ITestWebApp app)
    {
        Assert.Equal("a%2Fb", await Token(app, "a%252Fb"));
    }

    /// <summary>
    /// The query and fragment delimiters decode like any other character. They were already
    /// split off the target before the path was decoded.
    /// </summary>
    [VerifyTest]
    public async Task AnEscapedDelimiterIsDecoded(ITestWebApp app)
    {
        Assert.Equal("a?b", await Token(app, "a%3Fb"));
        Assert.Equal("a#b", await Token(app, "a%23b"));
    }

    /// <summary>
    /// A byte that is not valid UTF-8 is left as written, not replaced with U+FFFD.
    /// </summary>
    [VerifyTest]
    public async Task AnEscapeThatIsNotUtf8IsLeftAlone(ITestWebApp app)
    {
        Assert.Equal("%FF", await Token(app, "%FF"));
    }

    /// <summary>
    /// In either case. An escape is hex, and hex is case-insensitive - Kestrel decodes
    /// <c>%c3%a9</c> and leaves <c>%2f</c>, exactly as it does the capitals, and the token reads
    /// <c>%2f</c> as a separator.
    /// </summary>
    [VerifyTest]
    public async Task TheCaseOfAnEscapeDoesNotMatter(ITestWebApp app)
    {
        Assert.Equal("a/b", await Token(app, "a%2fb"));
        Assert.Equal("café", await Token(app, "caf%c3%a9"));
    }

    /// <summary>A plus is a plus in a path. Only a query string reads one as a space.</summary>
    [VerifyTest]
    public async Task APlusIsNotASpace(ITestWebApp app)
    {
        Assert.Equal("a+b", await Token(app, "a+b"));
    }

    /// <summary>Two characters that are not hex are not an escape.</summary>
    [VerifyTest]
    public async Task SomethingThatIsNotAnEscapeIsLeftAlone(ITestWebApp app)
    {
        Assert.Equal("a%zz", await Token(app, "a%zz"));
    }

    /// <summary>
    /// Nor are two characters that sit outside hex on the other side of it.
    /// </summary>
    [VerifyTest]
    public async Task DigitsBelowHexAreNotAnEscapeEither(ITestWebApp app)
    {
        Assert.Equal("a%-1b", await Token(app, "a%-1b"));
        Assert.Equal("a%G0b", await Token(app, "a%G0b"));
    }

    /// <summary>
    /// And neither is an escape that runs out of path before it has two digits.
    /// </summary>
    [VerifyTest]
    public async Task AnEscapeWithNothingAfterItIsLeftAlone(ITestWebApp app)
    {
        Assert.Equal("a%", await Token(app, "a%"));
        Assert.Equal("a%2", await Token(app, "a%2"));
    }
}
