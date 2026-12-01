using Hardened.Web.Runtime.Attributes;

namespace Hardened.IntegrationTests.AzureHttp.SUT;

/// <summary>
/// Routes a client has to percent-encode to reach: a token that can hold any character, and a
/// literal beside it that a client cannot send as written.
/// </summary>
public class NoticeController
{
    [Get("/notices/{name}")]
    public string Get(string name) => name;

    [Get("/notices/{id}/dismiss")]
    public string Dismiss(string id) => id;

    [Get("/notices/crème")]
    public string Creme() => "literal: crème";
}
