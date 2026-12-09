using Hardened.SourceGenerator.Web.Routing;
using Xunit;

namespace Hardened.SourceGenerator.Tests.Web.Routing;

public static class RoutingAssertExtensions
{
    public static void AssertNoChildren<T>(this RouteTreeNode<T> node)
    {
        Assert.Empty(node.ChildNodes);
    }

    public static void AssertNoLeafNodes<T>(this RouteTreeNode<T> node)
    {
        Assert.Empty(node.LeafNodes);
    }

    public static void AssertNoWildCardNodes<T>(this RouteTreeNode<T> node)
    {
        Assert.Empty(node.WildCardNodes);
    }

    public static void AssertCount<T>(this IReadOnlyList<T> list, int count)
    {
        Assert.Equal(count, list.Count);
    }

    public static void AssertPath<T>(this RouteTreeNode<T> node, string path)
    {
        Assert.Equal(path, node.Path);
    }

    public static IEnumerable<T> LeafValues<T>(this RouteTreeNode<T> node) =>
        node
            .LeafNodes.Select(leaf => leaf.Value)
            .Concat(node.ChildNodes.SelectMany(child => child.LeafValues()))
            .Concat(node.WildCardNodes.SelectMany(child => child.LeafValues()));
}
