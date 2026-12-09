using Hardened.Requests.Abstract.Responses;
using Xunit;

namespace Hardened.Requests.Abstract.Tests.Responses;

/// <summary>
/// The reason phrases RFC 9110 gives. A problem document's <c>title</c> and an ALB answer's
/// <c>statusDescription</c> are both read from this table, so each entry is on the wire.
/// </summary>
public class HttpStatusTextTests
{
    [VerifyTest]
    [Row(100, "Continue")]
    [Row(101, "Switching Protocols")]
    [Row(200, "OK")]
    [Row(201, "Created")]
    [Row(202, "Accepted")]
    [Row(203, "Non-Authoritative Information")]
    [Row(204, "No Content")]
    [Row(205, "Reset Content")]
    [Row(206, "Partial Content")]
    [Row(300, "Multiple Choices")]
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
    [Row(407, "Proxy Authentication Required")]
    [Row(408, "Request Timeout")]
    [Row(409, "Conflict")]
    [Row(410, "Gone")]
    [Row(411, "Length Required")]
    [Row(412, "Precondition Failed")]
    [Row(413, "Content Too Large")]
    [Row(414, "URI Too Long")]
    [Row(415, "Unsupported Media Type")]
    [Row(416, "Range Not Satisfiable")]
    [Row(417, "Expectation Failed")]
    [Row(421, "Misdirected Request")]
    [Row(422, "Unprocessable Content")]
    [Row(426, "Upgrade Required")]
    [Row(428, "Precondition Required")]
    [Row(429, "Too Many Requests")]
    [Row(431, "Request Header Fields Too Large")]
    [Row(451, "Unavailable For Legal Reasons")]
    [Row(500, "Internal Server Error")]
    [Row(501, "Not Implemented")]
    [Row(502, "Bad Gateway")]
    [Row(503, "Service Unavailable")]
    [Row(504, "Gateway Timeout")]
    [Row(505, "HTTP Version Not Supported")]
    public void EachStatusHasItsReasonPhrase(int status, string phrase)
    {
        Assert.Equal(phrase, HttpStatusText.ReasonPhrase(status));
    }

    [VerifyTest]
    [Row(0)]
    [Row(299)]
    [Row(418)]
    [Row(499)]
    [Row(599)]
    public void AStatusRfc9110DoesNotNameHasNone(int status)
    {
        Assert.Null(HttpStatusText.ReasonPhrase(status));
    }
}
