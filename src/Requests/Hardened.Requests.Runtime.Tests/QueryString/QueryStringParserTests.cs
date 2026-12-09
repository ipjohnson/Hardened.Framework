using Hardened.Requests.Runtime.QueryString;
using Microsoft.Extensions.Primitives;
using Xunit;

namespace Hardened.Requests.Runtime.Tests.QueryString;

/// <summary>
/// The one query string parser both the Kestrel host and the test host read through.
/// </summary>
/// <remarks>
/// It became one implementation because the two had drifted: the test host split on every
/// <c>'='</c> and stored the raw substring, so an encoded value answered 400 under test and 200 on
/// Kestrel. The cases below are the ones that told them apart.
/// </remarks>
public class QueryStringParserTests
{
    [VerifyTest]
    public void Parse_DecodesAPercentEscapedValue()
    {
        var encoded = Uri.EscapeDataString("2026-09-10T09:00:00+00:00");

        var result = QueryStringParser.Parse("asOf=" + encoded);

        Assert.Equal("2026-09-10T09:00:00+00:00", result.Get("asOf").ToString());
    }

    [VerifyTest]
    public void Parse_DecodesAPercentEscapedKey()
    {
        var result = QueryStringParser.Parse("as%20of=now");

        Assert.Equal("now", result.Get("as of").ToString());
    }

    /// <summary>
    /// Base64 pads with <c>'='</c>, which the old test-host parser dropped outright.
    /// </summary>
    [VerifyTest]
    public void Parse_KeepsAValueContainingAnEqualsSign()
    {
        var result = QueryStringParser.Parse("cursor=YWJjZA==");

        Assert.Equal("YWJjZA==", result.Get("cursor").ToString());
    }

    [VerifyTest]
    public void Parse_ReadsAPairWithNoValueAsAFlag()
    {
        var result = QueryStringParser.Parse("includeArchived&page=2");

        Assert.Equal("", result.Get("includeArchived").ToString());
        Assert.Equal("2", result.Get("page").ToString());
    }

    /// <summary>
    /// A form-encoded query writes a space as <c>'+'</c>; a literal plus arrives as <c>%2B</c>.
    /// </summary>
    [VerifyTest]
    public void Parse_ReadsAPlusAsASpaceAndAnEscapedPlusAsItself()
    {
        var result = QueryStringParser.Parse("title=East+of+Eden&offset=%2B2");

        Assert.Equal("East of Eden", result.Get("title").ToString());
        Assert.Equal("+2", result.Get("offset").ToString());
    }

    [VerifyTest]
    public void Parse_AcceptsALeadingQuestionMark()
    {
        var result = QueryStringParser.Parse("?page=2");

        Assert.Equal("2", result.Get("page").ToString());
    }

    [VerifyTest]
    [Row(null)]
    [Row("")]
    [Row("?")]
    public void Parse_IsEmptyForNothingToParse(string? raw)
    {
        Assert.Equal(0, QueryStringParser.Parse(raw).Count);
    }

    [VerifyTest]
    public void Parse_SkipsAnEmptyPair()
    {
        var result = QueryStringParser.Parse("page=2&&size=10");

        Assert.Equal(2, result.Count);
        Assert.Equal("10", result.Get("size").ToString());
    }

    [VerifyTest]
    public void Parse_KeepsAnEmptyValue()
    {
        var result = QueryStringParser.Parse("q=");

        Assert.Equal(1, result.Count);
        Assert.Equal("", result.Get("q").ToString());
    }

    [VerifyTest]
    public void ParseFromPath_TakesTheQueryFromAWholeRequestTarget()
    {
        var result = QueryStringParser.ParseFromPath("/reports/overdue?asOf=2026-09-10&page=2");

        Assert.Equal("2026-09-10", result.Get("asOf").ToString());
        Assert.Equal("2", result.Get("page").ToString());
    }

    [VerifyTest]
    [Row(null)]
    [Row("")]
    [Row("/reports/overdue")]
    [Row("/reports/overdue?")]
    public void ParseFromPath_IsEmptyWithoutAQuery(string? path)
    {
        Assert.Equal(0, QueryStringParser.ParseFromPath(path).Count);
    }

    /// <summary>
    /// The values, as an array xUnit will compare. <c>StringValues</c> indexes as <c>string?</c>,
    /// which its array overload refuses under the nullable annotations CI builds with.
    /// </summary>
    private static string[] Values(StringValues values) =>
        values.Select(value => value ?? "").ToArray();

    #region a repeated key

    /// <summary>
    /// A repeated key used to overwrite, so the array style OpenAPI defaults to arrived as its last
    /// value alone - and the loss happened here, before binding could see there was a list.
    /// </summary>
    [VerifyTest]
    public void ARepeatedKeyKeepsEveryValue()
    {
        Assert.Equal(
            ["EUR", "GBP"],
            Values(QueryStringParser.Parse("symbols=EUR&symbols=GBP").Get("symbols"))
        );
    }

    /// <summary>In the order they were sent, which is the order the handler receives them.</summary>
    [VerifyTest]
    public void ARepeatedKeyKeepsItsOrder()
    {
        Assert.Equal(["3", "1", "2"], Values(QueryStringParser.Parse("id=3&id=1&id=2").Get("id")));
    }

    /// <summary>One key however often it repeats, so Count stays the number of names.</summary>
    [VerifyTest]
    public void ARepeatedKeyIsCountedOnce()
    {
        Assert.Equal(1, QueryStringParser.Parse("symbols=EUR&symbols=GBP").Count);
    }

    [VerifyTest]
    public void ARepeatedKeyKeepsAnEmptyValue()
    {
        Assert.Equal(
            ["EUR", ""],
            Values(QueryStringParser.Parse("symbols=EUR&symbols=").Get("symbols"))
        );
    }

    [VerifyTest]
    public void EachRepeatIsDecodedOnItsOwn()
    {
        Assert.Equal(["a b", "c+d"], Values(QueryStringParser.Parse("q=a+b&q=c%2Bd").Get("q")));
    }

    #endregion

    /// <summary>
    /// The divergence itself: both hosts now answer the same for the same request target.
    /// </summary>
    [VerifyTest]
    public void ParseFromPath_AgreesWithParseOnTheSameQuery()
    {
        var encoded = Uri.EscapeDataString("2026-09-10T09:00:00+00:00");

        var fromPath = QueryStringParser.ParseFromPath("/reports/overdue?asOf=" + encoded);
        var fromQuery = QueryStringParser.Parse("asOf=" + encoded);

        Assert.Equal(fromQuery.Get("asOf").ToString(), fromPath.Get("asOf").ToString());
    }
}
