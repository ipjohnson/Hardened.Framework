using Hardened.Requests.Abstract.Headers;
using Hardened.Web.Runtime.Headers;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Hardened.Web.Runtime.Tests.Headers;

/// <summary>
/// Writing the one date format HTTP has, and reading back the three a client may send.
///
/// <para>
/// Both halves are wire format, and the failure in either direction is quiet: a date written
/// with its offset unconverted is off by hours, and a date a client sent in an older form and
/// nothing here could read is a full body where a 304 was due.
/// </para>
/// </summary>
public class HttpDateTests
{
    private static readonly DateTimeOffset Noon = new(2026, 8, 18, 12, 0, 0, TimeSpan.Zero);

    #region formatting

    [VerifyTest]
    public void FormatsTheFixedForm()
    {
        Assert.Equal("Tue, 18 Aug 2026 12:00:00 GMT", HttpDate.Format(Noon));
    }

    /// <summary>
    /// The format writes <c>GMT</c> whatever offset the value carries and does not shift the time
    /// to match, so the value has to be converted first.
    /// </summary>
    [VerifyTest]
    public void FormatConvertsToUtcFirst()
    {
        var local = new DateTimeOffset(2026, 8, 18, 14, 0, 0, TimeSpan.FromHours(2));

        Assert.Equal("Tue, 18 Aug 2026 12:00:00 GMT", HttpDate.Format(local));
    }

    [VerifyTest]
    public void FormatDropsAnythingBelowASecond()
    {
        Assert.Equal("Tue, 18 Aug 2026 12:00:00 GMT", HttpDate.Format(Noon.AddMilliseconds(750)));
    }

    #endregion

    #region truncating

    [VerifyTest]
    public void TruncateDropsAnythingBelowASecond()
    {
        Assert.Equal(Noon, HttpDate.Truncate(Noon.AddMilliseconds(999)));
        Assert.Equal(Noon, HttpDate.Truncate(Noon.AddTicks(1)));
    }

    [VerifyTest]
    public void TruncateConvertsToUtc()
    {
        var local = new DateTimeOffset(2026, 8, 18, 14, 0, 0, 500, TimeSpan.FromHours(2));

        var truncated = HttpDate.Truncate(local);

        Assert.Equal(Noon, truncated);
        Assert.Equal(TimeSpan.Zero, truncated.Offset);
    }

    #endregion

    #region parsing

    [VerifyTest]
    public void ParsesTheFixedForm()
    {
        Assert.True(
            HttpDate.TryParse(new StringValues("Tue, 18 Aug 2026 12:00:00 GMT"), out var parsed)
        );
        Assert.Equal(Noon, parsed);
        Assert.Equal(TimeSpan.Zero, parsed.Offset);
    }

    /// <summary>
    /// The obsolete forms RFC 9110 §5.6.7 says a recipient must still accept. asctime pads a
    /// single-digit day with a space rather than a zero.
    /// </summary>
    [VerifyTest]
    [Row("Tuesday, 18-Aug-26 12:00:00 GMT", 18)]
    [Row("Tue Aug 18 12:00:00 2026", 18)]
    [Row("Sat Aug  8 12:00:00 2026", 8)]
    public void ParsesTheObsoleteForms(string header, int day)
    {
        Assert.True(HttpDate.TryParse(new StringValues(header), out var parsed));
        Assert.Equal(new DateTimeOffset(2026, 8, day, 12, 0, 0, TimeSpan.Zero), parsed);
    }

    /// <summary>
    /// What the static content writer accepted before the parser moved here, kept so a date it
    /// read then is still read now.
    /// </summary>
    [VerifyTest]
    public void ParsesWhatTheInvariantCultureParses()
    {
        Assert.True(HttpDate.TryParse(new StringValues("2026-08-18T12:00:00Z"), out var parsed));
        Assert.Equal(Noon, parsed);
    }

    /// <summary>
    /// What a value written by <see cref="HttpDate.Format"/> reads back as, which is the
    /// round trip every conditional request makes.
    /// </summary>
    [VerifyTest]
    public void AFormattedDateReadsBackAsItself()
    {
        Assert.True(HttpDate.TryParse(new StringValues(HttpDate.Format(Noon)), out var parsed));
        Assert.Equal(Noon, parsed);
    }

    /// <summary>
    /// A conditional header that arrived twice is ignored rather than picked from, per RFC 9110
    /// §13.1.3.
    /// </summary>
    [VerifyTest]
    public void MoreThanOneMemberIsNotADate()
    {
        var two = new StringValues([
            "Tue, 18 Aug 2026 12:00:00 GMT",
            "Tue, 18 Aug 2026 13:00:00 GMT",
        ]);

        Assert.False(HttpDate.TryParse(two, out _));
    }

    [VerifyTest]
    [Row(null)]
    [Row("")]
    [Row("   ")]
    [Row("not a date")]
    [Row("\"OybX3FuqNfSKoSm+h1FJqQ==\"")]
    public void AnythingElseIsNotADate(string? header)
    {
        Assert.False(
            HttpDate.TryParse(header == null ? StringValues.Empty : new StringValues(header), out _)
        );
    }

    #endregion
}
