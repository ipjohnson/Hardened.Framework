using Hardened.SourceGenerator.Models.Request;
using Hardened.SourceGenerator.OpenApiDocument;
using Hardened.Web.Runtime.Headers;
using Hardened.Web.Runtime.Responses;
using Xunit;

namespace Hardened.SourceGenerator.Tests.OpenApiDocument;

/// <summary>
/// The <c>description</c> every response object carries, and the equality that keeps a response set
/// out of the incremental cache when it changes.
/// </summary>
/// <remarks>
/// These are read by whoever reads the document, so the phrase is the status's registered name
/// rather than something invented. A table is only as good as the entry nobody checked, which is
/// why every one of them is asserted rather than a sample.
/// </remarks>
public class HttpResponseDescriptionTests
{
    [VerifyTest]
    [Row(200, "OK")]
    [Row(201, "Created")]
    [Row(202, "Accepted")]
    [Row(204, "No Content")]
    [Row(206, "Partial Content")]
    [Row(301, "Moved Permanently")]
    [Row(302, "Found")]
    [Row(303, "See Other")]
    [Row(304, "Not Modified")]
    [Row(307, "Temporary Redirect")]
    [Row(308, "Permanent Redirect")]
    [Row(400, "Bad Request")]
    [Row(401, "Unauthorized")]
    [Row(402, "Payment Required")]
    [Row(403, "Forbidden")]
    [Row(404, "Not Found")]
    [Row(405, "Method Not Allowed")]
    [Row(406, "Not Acceptable")]
    [Row(408, "Request Timeout")]
    [Row(409, "Conflict")]
    [Row(410, "Gone")]
    [Row(412, "Precondition Failed")]
    [Row(413, "Content Too Large")]
    [Row(415, "Unsupported Media Type")]
    [Row(422, "Unprocessable Content")]
    [Row(428, "Precondition Required")]
    [Row(429, "Too Many Requests")]
    [Row(500, "Internal Server Error")]
    [Row(501, "Not Implemented")]
    [Row(502, "Bad Gateway")]
    [Row(503, "Service Unavailable")]
    [Row(504, "Gateway Timeout")]
    public void EveryListedStatusHasItsRegisteredName(int status, string expected)
    {
        Assert.Equal(expected, HttpResponseDescription.For(status));
    }

    /// <summary>
    /// An unlisted status names itself rather than saying "Error", so a document declaring an
    /// unusual code still tells a reader which one - and never calls a 2xx a failure.
    /// </summary>
    [VerifyTest]
    [Row(207)]
    [Row(418)]
    [Row(599)]
    public void AnUnlistedStatusNamesItself(int status)
    {
        var description = HttpResponseDescription.For(status);

        Assert.Contains(status.ToString(), description, StringComparison.Ordinal);
        Assert.DoesNotContain("Error", description, StringComparison.Ordinal);
    }

    #region response set equality

    private static HandlerSchema Schema(string json) =>
        new(json, new[] { new SchemaComponent("Todo", json) });

    /// <summary>
    /// This reaches RequestHandlerModel's equality, which is a Roslyn cache key. A reference
    /// comparison here would report two identical response sets as different on every edit and is
    /// one refactor from reporting two different ones as the same.
    /// </summary>
    [VerifyTest]
    public void IdenticallyBuiltResponsesAreEqual()
    {
        var first = new ResponseSchemaModel(404, "Not Found", Schema("{}"));
        var second = new ResponseSchemaModel(404, "Not Found", Schema("{}"));

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    [VerifyTest]
    public void ResponsesDifferingInAnyMemberAreNotEqual()
    {
        var baseline = new ResponseSchemaModel(404, "Not Found", Schema("{}"));

        Assert.NotEqual(baseline, new ResponseSchemaModel(409, "Not Found", Schema("{}")));
        Assert.NotEqual(baseline, new ResponseSchemaModel(404, "Gone", Schema("{}")));
        Assert.NotEqual(baseline, new ResponseSchemaModel(404, "Not Found", Schema("{\"a\":1}")));
    }

    /// <summary>
    /// A status that declares no body is not the same as one whose body happens to be empty - the
    /// first tells a generated client not to wait for one.
    /// </summary>
    [VerifyTest]
    public void ABodylessResponseIsNotEqualToOneWithABody()
    {
        Assert.NotEqual(
            new ResponseSchemaModel(204, "No Content", null),
            new ResponseSchemaModel(204, "No Content", Schema("{}"))
        );
    }

    [VerifyTest]
    public void AResponseIsNotEqualToAnUnrelatedObject()
    {
        Assert.False(new ResponseSchemaModel(404, "Not Found", null).Equals("not a response"));
    }

    [VerifyTest]
    public void TwoBodylessResponsesAreEqual()
    {
        var first = new ResponseSchemaModel(204, "No Content", null);
        var second = new ResponseSchemaModel(204, "No Content", null);

        Assert.Equal(first, second);
        Assert.Equal(first.GetHashCode(), second.GetHashCode());
    }

    #endregion
}
