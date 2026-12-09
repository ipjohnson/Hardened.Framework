using Hardened.Web.Runtime.Routing;
using Xunit;

namespace Hardened.Web.Runtime.Tests.Routing;

/// <summary>
/// The constraint vocabulary, resolved the way a template registered at run time resolves it.
/// </summary>
/// <remarks>
/// The names, their arities and their precedence numbers are the ones the generator compiles and
/// the routing guide publishes. This file is what holds the two readings of that vocabulary
/// together: a name the generator emits a call for and this refuses would be a route that builds
/// one way and fails to register the other.
/// </remarks>
public class RouteConstraintChainTests
{
    [VerifyTest]
    [Row("int", "7", "seven")]
    [Row("long", "7", "seven")]
    [Row("guid", "3f2504e0-4f89-11d3-9a0c-0305e82c3301", "nope")]
    [Row("bool", "true", "yes")]
    [Row("decimal", "4.5", "four")]
    [Row("date", "2026-09-13", "13/09/2026")]
    [Row("datetime", "2026-09-13T10:00:00Z", "yesterday")]
    [Row("alpha", "abc", "ab1")]
    [Row("slug", "blue-hat", "Blue-Hat")]
    [Row("hex", "deadbeef", "ghijkl")]
    [Row("length(3)", "abc", "abcd")]
    [Row("length(2,4)", "abc", "abcde")]
    [Row("minlength(3)", "abcd", "ab")]
    [Row("maxlength(3)", "ab", "abcd")]
    [Row("min(5)", "6", "4")]
    [Row("max(5)", "4", "6")]
    [Row("range(1,9)", "5", "11")]
    public void EveryBuiltInNameResolvesToItsTest(string chain, string passes, string fails)
    {
        Assert.True(
            RouteConstraintChain.TryResolve(chain, null, out var tests, out _, out var error),
            error
        );
        Assert.True(RouteConstraintChain.Passes(tests, passes));
        Assert.False(RouteConstraintChain.Passes(tests, fails));
    }

    /// <remarks>
    /// Lower is narrower and is tried first. The numbers are declared rather than inferred, and
    /// this is the whole specification of them.
    /// </remarks>
    [VerifyTest]
    [Row("guid", 10)]
    [Row("date", 15)]
    [Row("datetime", 15)]
    [Row("bool", 20)]
    [Row("int", 30)]
    [Row("min", 32)]
    [Row("max", 32)]
    [Row("range", 32)]
    [Row("long", 35)]
    [Row("decimal", 40)]
    [Row("hex", 50)]
    [Row("alpha", 60)]
    [Row("slug", 70)]
    [Row("length", 80)]
    [Row("minlength", 80)]
    [Row("maxlength", 80)]
    [Row("isbn", RouteConstraintChain.CustomPrecedence)]
    public void EveryNameHasItsPublishedPrecedence(string name, int rank) =>
        Assert.Equal(rank, RouteConstraintChain.Rank(name));

    [VerifyTest]
    public void NoChainConstrainsNothing()
    {
        Assert.True(
            RouteConstraintChain.TryResolve(null, null, out var tests, out var rank, out _)
        );
        Assert.Empty(tests);
        Assert.Equal(RouteConstraintChain.UnconstrainedPrecedence, rank);
    }

    /// <remarks>
    /// The narrowest term in the chain decides where the token sorts, because passing the chain
    /// means passing all of it.
    /// </remarks>
    [VerifyTest]
    public void AChainSortsByItsNarrowestTerm()
    {
        Assert.True(RouteConstraintChain.TryResolve("slug:int", null, out _, out var rank, out _));
        Assert.Equal(30, rank);
    }

    [VerifyTest]
    public void EveryTermInAChainHasToPass()
    {
        Assert.True(
            RouteConstraintChain.TryResolve("int:min(5)", null, out var tests, out _, out _)
        );
        Assert.True(RouteConstraintChain.Passes(tests, "6"));
        Assert.False(RouteConstraintChain.Passes(tests, "4"));
        Assert.False(RouteConstraintChain.Passes(tests, "six"));
    }

    /// <remarks>
    /// A declared constraint is a <c>bool(ReadOnlySpan&lt;char&gt;)</c> and takes nothing, so a
    /// template calling one with arguments is told that rather than told the name is unknown.
    /// </remarks>
    [VerifyTest]
    public void ADeclaredConstraintCalledWithArgumentsIsReported()
    {
        var declared = new Dictionary<string, RouteConstraintTest>
        {
            { "isbn", static value => value.Length == 13 },
        };

        Assert.False(
            RouteConstraintChain.TryResolve("isbn(13)", declared, out _, out _, out var error)
        );
        Assert.Contains("takes no arguments", error);

        Assert.False(RouteConstraintChain.TryResolve("ean(13)", declared, out _, out _, out error));
        Assert.Contains("nothing declares a route constraint", error);
    }

    [VerifyTest]
    public void ADeclaredConstraintSortsAfterEveryBuiltIn()
    {
        var declared = new Dictionary<string, RouteConstraintTest>
        {
            { "isbn", static value => value.Length == 13 },
        };

        Assert.True(
            RouteConstraintChain.TryResolve("isbn", declared, out var tests, out var rank, out _)
        );
        Assert.Equal(RouteConstraintChain.CustomPrecedence, rank);
        Assert.True(RouteConstraintChain.Passes(tests, "9780306406157"));
    }

    [VerifyTest]
    [Row("", "empty term")]
    [Row("int:", "empty term")]
    [Row("isbn", "nothing declares a route constraint")]
    [Row("length)", "')' with no '('")]
    [Row("(3)", "not a name followed by its arguments")]
    [Row("length(3", "not a name followed by its arguments")]
    [Row("length()", "no arguments between its brackets")]
    [Row("length(x)", "takes whole numbers")]
    [Row("int(3)", "takes no arguments")]
    [Row("length(1,2,3)", "does not take 3")]
    [Row("minlength(1,2)", "does not take 2")]
    [Row("maxlength(1,2)", "does not take 2")]
    [Row("min(1,2)", "does not take 2")]
    [Row("max(1,2)", "does not take 2")]
    [Row("range(1)", "does not take 1")]
    [Row("isbn(3)", "nothing declares a route constraint")]
    public void AChainThatIsNotOneIsReported(string chain, string expected)
    {
        Assert.False(
            RouteConstraintChain.TryResolve("int:" + chain, null, out _, out _, out var error)
        );
        Assert.Contains(expected, error);
    }
}
