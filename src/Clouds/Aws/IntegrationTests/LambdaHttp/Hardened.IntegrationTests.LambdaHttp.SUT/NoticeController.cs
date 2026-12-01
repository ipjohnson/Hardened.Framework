using Hardened.Web.Runtime.Attributes;

namespace Hardened.IntegrationTests.LambdaHttp.SUT;

/// <summary>
/// Routes a client has to percent-encode to reach: a token that can hold any character, and two
/// literals beside it that a client cannot send as written.
/// </summary>
public class NoticeController
{
    [Get("/notices/{name}")]
    public string Get(string name) => name;

    [Get("/notices/{id}/dismiss")]
    public string Dismiss(string id) => id;

    [Get("/notices/menu du jour")]
    public string Menu() => "literal: menu du jour";

    [Get("/notices/crème")]
    public string Creme() => "literal: crème";
}
