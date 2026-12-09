using Hardened.SourceGenerator.Web.Routing;
using Xunit;

namespace Hardened.SourceGenerator.Tests.Web;

/// <summary>
/// A route read by something that is not the router: the document's path template, the constraint
/// guarding one token, and whether there is any constraint at all.
/// </summary>
public class RouteTemplateTests
{
    [VerifyTest]
    [Row("/todos", "/todos")]
    [Row("/todos/{id}", "/todos/{id}")]
    [Row("/todos/{id:int}", "/todos/{id}")]
    [Row("/todos/{id:int:min(1)}", "/todos/{id}")]
    [Row("/files/{*path}", "/files/{path}")]
    [Row("/files/{*path:slug}", "/files/{path}")]
    [Row("/a/{x:int}/b/{y:guid}/c", "/a/{x}/b/{y}/c")]
    // Malformed templates are the route token diagnostics' to report, not this one's to repair.
    [Row("/todos/{id", "/todos/{id")]
    public void NamesOnlyKeepsTheNameAndNothingElse(string path, string template)
    {
        Assert.Equal(template, RouteTemplate.NamesOnly(path));
    }

    [VerifyTest]
    [Row("/todos/{id:int}", "id", "int")]
    [Row("/todos/{id:int:min(1)}", "id", "int:min(1)")]
    [Row("/todos/{id}", "id", "")]
    [Row("/files/{*path:slug}", "path", "slug")]
    [Row("/a/{x:int}/b/{y:guid}", "y", "guid")]
    // A parameter that binds from the query or a header is not in the route, and nothing guards it.
    [Row("/todos/{id:int}", "limit", "")]
    // By whole name: a prefix is a different token, and reading its constraint as this one's would
    // delete a 400 the shorter token can still answer.
    [Row("/todos/{identifier:int}", "id", "")]
    [Row("/todos/{id}/{identifier:int}", "id", "")]
    public void ConstraintOnAnswersForOneToken(string path, string token, string chain)
    {
        Assert.Equal(chain, RouteTemplate.ConstraintOn(path, token));
    }

    [VerifyTest]
    [Row("/todos", false)]
    [Row("/todos/{id}", false)]
    [Row("/todos/{id:int}", true)]
    [Row("/a/{x}/b/{y:guid}", true)]
    [Row("/todos/{id", false)]
    public void HasConstraintAsksTheWholeRoute(string path, bool constrained)
    {
        Assert.Equal(constrained, RouteTemplate.HasConstraint(path));
    }
}
