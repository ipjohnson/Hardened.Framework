using System.Globalization;
using Hardened.Web.Runtime.Routing;
using Xunit;

namespace Hardened.Web.Runtime.Tests.Routing;

/// <summary>
/// The constraint tests themselves, driven directly.
/// </summary>
/// <remarks>
/// The generator suite drives these through a compiled route table, which proves the emit and the
/// wiring. It does not reach the edges — an empty segment, a hyphen in the wrong place, a date that
/// is well-formed but not a real day — and those are where a character loop goes wrong. Cheaper to
/// pin here than through a generated table, and every branch is reachable from this file.
/// </remarks>
public class RouteConstraintsTests
{
    [VerifyTest]
    [Row("42", true)]
    [Row("-7", true)]
    [Row("0", true)]
    [Row("2147483648", false)] // one past int.MaxValue
    [Row("4.5", false)]
    [Row("1,000", false)] // a culture-sensitive parse would take the group separator
    [Row("abc", false)]
    [Row("", false)]
    public void IsInt(string value, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsInt(value));

    [VerifyTest]
    [Row("9007199254740993", true)]
    [Row("-1", true)]
    [Row("abc", false)]
    [Row("", false)]
    public void IsLong(string value, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsLong(value));

    [VerifyTest]
    [Row("3f2504e0-4f89-11d3-9a0c-0305e82c3301", true)]
    [Row("3f2504e04f8911d39a0c0305e82c3301", true)]
    [Row("not-a-guid", false)]
    [Row("", false)]
    public void IsGuid(string value, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsGuid(value));

    [VerifyTest]
    [Row("true", true)]
    [Row("False", true)]
    [Row("yes", false)]
    [Row("1", false)]
    [Row("", false)]
    public void IsBool(string value, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsBool(value));

    /// <summary>
    /// No thousands separator. <c>NumberStyles.Number</c> allows one, which under the invariant
    /// culture made <c>4,5</c> parse as 45 — so a resource had several URLs for one value.
    /// </summary>
    [VerifyTest]
    [Row("4.5", true)]
    [Row("-0.25", true)]
    [Row("42", true)]
    [Row("1,000", false)]
    [Row("4,5", false)]
    [Row("abc", false)]
    [Row("", false)]
    public void IsDecimal(string value, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsDecimal(value));

    /// <summary>
    /// ISO 8601 only. <c>DateTime.TryParse</c> would take most of these, which is the point of not
    /// using it: a URL is the same string in every locale.
    /// </summary>
    [VerifyTest]
    [Row("2026-08-17", true)]
    [Row("2026-02-29", false)] // 2026 is not a leap year
    [Row("2026-13-01", false)]
    [Row("2026-8-17", false)] // not zero-padded
    [Row("12/06/2026", false)]
    [Row("17 August 2026", false)]
    [Row("", false)]
    public void IsDate(string value, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsDate(value));

    [VerifyTest]
    [Row("2026-08-17T09:30:00Z", true)]
    [Row("2026-08-17T09:30:00.1234567Z", true)]
    [Row("2026-08-17T09:30:00+02:00", true)]
    [Row("2026-08-17T09:30Z", true)]
    [Row("2026-08-17", true)]
    [Row("2026-08-17 09:30", false)] // space instead of T
    [Row("not-a-time", false)]
    [Row("", false)]
    public void IsDateTime(string value, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsDateTime(value));

    [VerifyTest]
    [Row("beta", true)]
    [Row("Beta", true)]
    [Row("beta2", false)]
    [Row("be-ta", false)]
    [Row("", false)]
    public void IsAlpha(string value, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsAlpha(value));

    [VerifyTest]
    [Row("0f9AC3", true)]
    [Row("abcdef", true)]
    [Row("0123456789", true)]
    [Row("0g9", false)]
    [Row("0x1f", false)]
    [Row("", false)]
    public void IsHex(string value, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsHex(value));

    /// <summary>
    /// A slug is a canonical form, so every way of writing the same words twice has to fail — or the
    /// resource has several URLs, which is the thing a slug exists to avoid.
    /// </summary>
    [VerifyTest]
    [Row("my-first-post", true)]
    [Row("post", true)]
    [Row("2026-recap", true)]
    [Row("a-b-c-d", true)]
    [Row("-leading", false)]
    [Row("trailing-", false)]
    [Row("double--hyphen", false)]
    [Row("Upper", false)]
    [Row("under_score", false)]
    [Row("-", false)]
    [Row("", false)]
    public void IsSlug(string value, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsSlug(value));

    [VerifyTest]
    [Row("abc123", 6, true)]
    [Row("abc12", 6, false)]
    [Row("", 0, true)]
    public void IsLengthExact(string value, int length, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsLength(value, length));

    [VerifyTest]
    [Row("abcd", 3, 9, true)]
    [Row("ab", 3, 9, false)]
    [Row("abcdefghij", 3, 9, false)]
    [Row("abc", 3, 3, true)]
    public void IsLengthBounded(string value, int min, int max, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsLength(value, min, max));

    [VerifyTest]
    [Row("abcd", 4, true)]
    [Row("abc", 4, false)]
    public void IsMinLength(string value, int min, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsMinLength(value, min));

    [VerifyTest]
    [Row("abcd", 4, true)]
    [Row("abcde", 4, false)]
    public void IsMaxLength(string value, int max, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsMaxLength(value, max));

    /// <summary>
    /// The parse is part of the constraint, so a non-integer fails the bound rather than throwing.
    /// </summary>
    [VerifyTest]
    [Row("1", 1, true)]
    [Row("0", 1, false)]
    [Row("-1", 0, false)]
    [Row("abc", 1, false)]
    [Row("", 1, false)]
    public void IsMin(string value, long min, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsMin(value, min));

    [VerifyTest]
    [Row("10", 10, true)]
    [Row("11", 10, false)]
    [Row("abc", 10, false)]
    public void IsMax(string value, long max, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsMax(value, max));

    [VerifyTest]
    [Row("250", 1, 500, true)]
    [Row("1", 1, 500, true)]
    [Row("500", 1, 500, true)]
    [Row("0", 1, 500, false)]
    [Row("501", 1, 500, false)]
    [Row("abc", 1, 500, false)]
    public void IsRange(string value, long min, long max, bool expected) =>
        Assert.Equal(expected, RouteConstraints.IsRange(value, min, max));

    /// <summary>
    /// A route is part of a URL, which is the same string in every locale. Parsing under an ambient
    /// culture would make the same request match on one machine and not another.
    /// </summary>
    [VerifyTest]
    public void ParsingDoesNotFollowTheAmbientCulture()
    {
        var original = CultureInfo.CurrentCulture;

        try
        {
            // de-DE swaps the decimal point and the group separator.
            CultureInfo.CurrentCulture = new CultureInfo("de-DE");

            Assert.False(RouteConstraints.IsInt("1.000"));
            Assert.True(RouteConstraints.IsDecimal("4.5"));
            Assert.False(RouteConstraints.IsDecimal("4,5"));
            Assert.True(RouteConstraints.IsDate("2026-08-17"));
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }
}
