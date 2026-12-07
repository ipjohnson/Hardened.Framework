using Hardened.Shared.Testing.Attributes;
using Hardened.Shared.Testing.Tests.Infrastructure;

namespace Hardened.Shared.Testing.Tests.Attributes;

/// <summary>
/// <see cref="AttributeCollection"/> is where "the narrower declaration wins" is actually decided.
/// Every attribute the harness honours — the entry point, the environment name, the registration and
/// startup hooks — is found through it, so the rules below are the ones a consumer sees when they
/// move an attribute from a class up to an assembly.
/// </summary>
public partial class AttributeCollectionTests
{
    private sealed class Marker : Attribute
    {
        public Marker(string scope)
        {
            Scope = scope;
        }

        public string Scope { get; }
    }

    private sealed class Unrelated : Attribute;

    private sealed class OrderedMarker : Attribute, IHardenedOrderedAttribute
    {
        public OrderedMarker(string scope, int order)
        {
            Scope = scope;
            Order = order;
        }

        public string Scope { get; }

        public int Order { get; }
    }

    private static AttributeCollection Collection(
        object[]? method = null,
        object[]? @class = null,
        object[]? assembly = null
    ) => new(method ?? [], @class ?? [], assembly ?? []);

    [VerifyTest]
    public void MethodLevelDeclarationBeatsClassAndAssembly()
    {
        var collection = Collection(
            method: [new Marker("method")],
            @class: [new Marker("class")],
            assembly: [new Marker("assembly")]
        );

        (collection.GetAttribute<Marker>()?.Scope).Should().Be("method");
    }

    [VerifyTest]
    public void ClassLevelDeclarationBeatsAssemblyWhenTheMethodDeclaresNone()
    {
        var collection = Collection(
            @class: [new Marker("class")],
            assembly: [new Marker("assembly")]
        );

        (collection.GetAttribute<Marker>()?.Scope).Should().Be("class");
    }

    [VerifyTest]
    public void AssemblyLevelDeclarationIsUsedWhenNothingNarrowerDeclaresOne()
    {
        var collection = Collection(assembly: [new Marker("assembly")]);

        (collection.GetAttribute<Marker>()?.Scope).Should().Be("assembly");
    }

    [VerifyTest]
    public void MissingAttributeIsNullRatherThanAnError()
    {
        var collection = Collection(method: [new Unrelated()]);

        collection.GetAttribute<Marker>().Should().BeNull();
    }

    [VerifyTest]
    public void EnumerationRunsNarrowestScopeFirst()
    {
        var collection = Collection(
            method: [new Marker("method")],
            @class: [new Marker("class")],
            assembly: [new Marker("assembly")]
        );

        collection
            .OfType<Marker>()
            .Select(marker => marker.Scope)
            .Should()
            .Equal(["method", "class", "assembly"]);
    }

    [VerifyTest]
    public void GetAttributesCollectsEveryScopeRatherThanStoppingAtTheFirst()
    {
        var collection = Collection(
            method: [new Marker("method")],
            @class: [new Marker("class")],
            assembly: [new Marker("assembly"), new Unrelated()]
        );

        collection.GetAttributes<Marker>().Should().HaveCount(3);
    }

    /// <summary>
    /// The rule that makes <see cref="IHardenedOrderedAttribute"/> worth having: a hook declared on
    /// an assembly runs before one declared on the method when it asks to, so a package can put
    /// itself in front of the tests that consume it.
    /// </summary>
    [VerifyTest]
    public void DeclaredOrderOutranksScopeForOrderedAttributes()
    {
        var collection = Collection(
            method: [new OrderedMarker("method", 30)],
            @class: [new OrderedMarker("class", 10)],
            assembly: [new OrderedMarker("assembly", 20)]
        );

        collection
            .GetAttributes<OrderedMarker>()
            .Select(marker => marker.Scope)
            .Should()
            .Equal(["class", "assembly", "method"]);
    }

    [VerifyTest]
    public void UnorderedAttributesKeepScopeOrder()
    {
        var collection = Collection(
            method: [new Marker("method")],
            @class: [new Marker("class")],
            assembly: [new Marker("assembly")]
        );

        collection
            .GetAttributes<Marker>()
            .Select(marker => marker.Scope)
            .Should()
            .Equal(["method", "class", "assembly"]);
    }

    /// <summary>
    /// Sorting is requested from the type argument, not from the instances. Asking for a plain
    /// <c>Attribute</c> that happens to be ordered leaves the list in scope order.
    /// </summary>
    [VerifyTest]
    public void OrderingIsDecidedByTheRequestedTypeNotTheInstances()
    {
        var collection = Collection(
            method: [new OrderedMarker("method", 30)],
            @class: [new OrderedMarker("class", 10)]
        );

        collection
            .GetAttributes<Attribute>()
            .OfType<OrderedMarker>()
            .Select(marker => marker.Scope)
            .Should()
            .Equal(["method", "class"]);
    }

    [RecordingRegistration("class")]
    private class DeclaresAttributesAtEveryLevel
    {
        [RecordingRegistration("method")]
        public void Method() { }
    }

    /// <summary>
    /// The reflection half. Everything above works on a collection built by hand; this is what
    /// proves the three buckets are filled from the three places a consumer can declare an
    /// attribute, including the assembly — see Bootstrap.cs.
    /// </summary>
    [VerifyTest]
    public void FromMethodInfoFillsAllThreeScopesFromReflection()
    {
        var method = typeof(DeclaresAttributesAtEveryLevel).GetMethod(
            nameof(DeclaresAttributesAtEveryLevel.Method)
        )!;

        var collection = AttributeCollection.FromMethodInfo(method);

        IsExactly<RecordingRegistrationAttribute>(Single(collection.MethodAttributes))
            .Name.Should()
            .Be("method");
        IsExactly<RecordingRegistrationAttribute>(Single(collection.ClassAttributes))
            .Name.Should()
            .Be("class");
        collection
            .AssemblyAttributes.Any(attribute => attribute is EnvironmentNameAttribute)
            .Should()
            .BeTrue();
    }
}
