using Hardened.Web.Runtime.Attributes;

namespace Hardened.IntegrationTests.WebApp.SUT.Controllers;

/// <summary>
/// Tokens whose value can hold a <c>/</c> or a <c>%</c>, which a client sends escaped.
/// </summary>
/// <remarks>
/// <c>EncodedTokenTests</c> sends <c>a%2Fb</c> and <c>a%252Fb</c> to both routes, through the
/// harness and over Kestrel and ASP.NET Core. The second route has a token that shares its segment
/// with a literal, which the generated table accepts and the runtime table does not.
/// </remarks>
[BasePath("/notices")]
public class NoticeController
{
    [Get("/{id}/dismiss")]
    public string Dismiss(string id) => id;

    [Get("/{id}.json")]
    public string AsJson(string id) => id;
}
