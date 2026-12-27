using Hardened.Requests.Abstract.Execution;
using Hardened.Requests.Abstract.Headers;
using Hardened.Requests.Abstract.Responses;
using Hardened.Web.Runtime.Attributes;
using Hardened.Web.Runtime.Conditional;
using Hardened.Web.Runtime.Headers;

namespace Hardened.IntegrationTests.LambdaHttp.SUT;

/// <summary>
/// Headers whose values hold a comma: a date a conditional GET compares, a date bound to a
/// <c>string</c>, and a list.
/// </summary>
public class ConditionalController
{
    /// <summary>When the document last changed, to the second, which is all the header carries.</summary>
    public static readonly DateTimeOffset UpdatedAt = new(2026, 9, 1, 12, 0, 0, TimeSpan.Zero);

    [Get("/conditional/document")]
    [ConditionalGet]
    [AnswersHeader(200, KnownHeaders.LastModified, Description = "When the document last changed.")]
    public string Read(IExecutionContext context)
    {
        context.Response.Headers[KnownHeaders.LastModified] = HttpDate.Format(UpdatedAt);

        return "document";
    }

    [Get("/headers/date")]
    public string Date([FromHeader("X-Date")] string date) => date;

    [Get("/headers/tags")]
    public string Tags([FromHeader("X-Tag")] List<string>? tags) =>
        tags == null ? "none" : string.Join("|", tags);
}
