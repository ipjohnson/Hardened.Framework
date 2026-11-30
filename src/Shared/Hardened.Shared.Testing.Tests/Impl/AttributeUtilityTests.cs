using System.Reflection;
using Hardened.Shared.Testing.Impl;

[assembly: Hardened.Shared.Testing.Tests.Impl.AttributeUtilityTests.Scoped("assembly")]

namespace Hardened.Shared.Testing.Tests.Impl;

/// <summary>
/// The reflection walk that feeds the attribute stack behind a Hardened test's container.
/// </summary>
/// <remarks>
/// <para>
/// CI measured it at <b>40% line / 38.8% branch</b>, the worst branch coverage of anything in
/// <c>Hardened.Shared.Testing</c>. <c>AttributeCollectionTests</c> covers the collection this feeds,
/// built from arrays a test hands it; nothing drove the reflection that fills those arrays from a
/// real method, class and assembly.
/// </para>
/// <para>
/// <b>The two families search in opposite directions, and that is the point of this file.</b>
/// <c>GetTestAttribute</c> returns the narrowest declaration — parameter, then method, then class,
/// then assembly, first match wins. <c>GetTestAttributes</c> accumulates the other way round —
/// assembly, class, method, parameter. Both are defensible and they are not the same rule, so a
/// caller that assumes one order and gets the other reads the wrong attribute with no error
/// anywhere.
/// </para>
/// </remarks>
public partial class AttributeUtilityTests
{
    [AttributeUsage(
        AttributeTargets.Assembly
            | AttributeTargets.Class
            | AttributeTargets.Method
            | AttributeTargets.Parameter,
        AllowMultiple = true
    )]
    public sealed class ScopedAttribute : Attribute
    {
        public ScopedAttribute(string scope)
        {
            Scope = scope;
        }

        public string Scope { get; }
    }

    private sealed class UnrelatedAttribute : Attribute;

    private static MethodInfo MethodOf(Type type, string name) =>
        type.GetMethod(name, BindingFlags.Public | BindingFlags.Instance | BindingFlags.NonPublic)!;

    private static ParameterInfo ParameterOf(Type type, string name) =>
        MethodOf(type, name).GetParameters()[0];

    #region fixtures

    [Scoped("class")]
    private class DecoratedClass
    {
        [Scoped("method")]
        public void MethodDeclares([Scoped("parameter")] string value) { }

        [Scoped("method")]
        public void MethodOnly(string value) { }

        public void ClassOnly(string value) { }
    }

    private class PlainClass
    {
        public void AssemblyOnly(string value) { }

        public void NoneAnywhere(string value) { }
    }

    #endregion

    #region GetTestAttribute — narrowest wins

    [VerifyTest]
    public void AMethodPrefersItsOwnDeclaration()
    {
        Verify(
            MethodOf(typeof(DecoratedClass), nameof(DecoratedClass.MethodOnly))
                .GetTestAttribute<ScopedAttribute>()!
                .Scope == "method"
        );
    }

    [VerifyTest]
    public void AMethodFallsBackToItsClass()
    {
        Verify(
            MethodOf(typeof(DecoratedClass), nameof(DecoratedClass.ClassOnly))
                .GetTestAttribute<ScopedAttribute>()!
                .Scope == "class"
        );
    }

    [VerifyTest]
    public void AMethodFallsBackToTheAssembly()
    {
        Verify(
            MethodOf(typeof(PlainClass), nameof(PlainClass.AssemblyOnly))
                .GetTestAttribute<ScopedAttribute>()!
                .Scope == "assembly"
        );
    }

    [VerifyTest]
    public void AnAttributeDeclaredNowhereIsNull()
    {
        Verify(
            MethodOf(typeof(PlainClass), nameof(PlainClass.NoneAnywhere))
                .GetTestAttribute<UnrelatedAttribute>()
                is null
        );
    }

    /// <summary>
    /// The parameter is narrower than the method it is on.
    /// </summary>
    [VerifyTest]
    public void AParameterPrefersItsOwnDeclaration()
    {
        Verify(
            ParameterOf(typeof(DecoratedClass), nameof(DecoratedClass.MethodDeclares))
                .GetTestAttribute<ScopedAttribute>()!
                .Scope == "parameter"
        );
    }

    [VerifyTest]
    public void AParameterFallsBackToItsMethod()
    {
        Verify(
            ParameterOf(typeof(DecoratedClass), nameof(DecoratedClass.MethodOnly))
                .GetTestAttribute<ScopedAttribute>()!
                .Scope == "method"
        );
    }

    [VerifyTest]
    public void AParameterFallsBackToItsClass()
    {
        Verify(
            ParameterOf(typeof(DecoratedClass), nameof(DecoratedClass.ClassOnly))
                .GetTestAttribute<ScopedAttribute>()!
                .Scope == "class"
        );
    }

    [VerifyTest]
    public void AParameterFallsBackToTheAssembly()
    {
        Verify(
            ParameterOf(typeof(PlainClass), nameof(PlainClass.AssemblyOnly))
                .GetTestAttribute<ScopedAttribute>()!
                .Scope == "assembly"
        );
    }

    [VerifyTest]
    public void AParameterAttributeDeclaredNowhereIsNull()
    {
        Verify(
            ParameterOf(typeof(PlainClass), nameof(PlainClass.NoneAnywhere))
                .GetTestAttribute<UnrelatedAttribute>()
                is null
        );
    }

    #endregion

    #region GetTestAttributes — every scope, widest first

    /// <summary>
    /// Every scope, not the first that matches. A method-level attribute does not suppress the
    /// class's — that is what lets a class declare a shared mock and a method add one.
    /// </summary>
    [VerifyTest]
    public void EveryScopeContributesToAMethodsAttributes()
    {
        var scopes = MethodOf(typeof(DecoratedClass), nameof(DecoratedClass.MethodOnly))
            .GetTestAttributes<ScopedAttribute>()
            .Select(attribute => attribute.Scope)
            .ToArray();

        Verify(scopes.SequenceEqual(["assembly", "class", "method"]));
    }

    /// <summary>
    /// <b>The opposite order to <c>GetTestAttribute</c>.</b> That method returns the narrowest
    /// declaration; this one lists the widest first. Whatever consumes the list decides which end
    /// wins, and it has to know which end it is being handed.
    /// </summary>
    [VerifyTest]
    public void TheAccumulatedOrderIsWidestFirst()
    {
        var scopes = ParameterOf(typeof(DecoratedClass), nameof(DecoratedClass.MethodDeclares))
            .GetTestAttributes<ScopedAttribute>()
            .Select(attribute => attribute.Scope)
            .ToArray();

        Verify(scopes.SequenceEqual(["assembly", "class", "method", "parameter"]));

        // The single-attribute lookup answers with the last of these, not the first.
        Verify(
            ParameterOf(typeof(DecoratedClass), nameof(DecoratedClass.MethodDeclares))
                .GetTestAttribute<ScopedAttribute>()!
                .Scope == scopes[^1]
        );
    }

    [VerifyTest]
    public void AParameterWithNoDeclarationStillCollectsTheWiderScopes()
    {
        var scopes = ParameterOf(typeof(DecoratedClass), nameof(DecoratedClass.ClassOnly))
            .GetTestAttributes<ScopedAttribute>()
            .Select(attribute => attribute.Scope)
            .ToArray();

        Verify(scopes.SequenceEqual(["assembly", "class"]));
    }

    [VerifyTest]
    public void AMethodOnAnUndecoratedClassStillCollectsTheAssembly()
    {
        Verify(
            MethodOf(typeof(PlainClass), nameof(PlainClass.AssemblyOnly))
                .GetTestAttributes<ScopedAttribute>()
                .Select(attribute => attribute.Scope)
                .SequenceEqual(["assembly"])
        );
    }

    [VerifyTest]
    public void AnAttributeDeclaredNowhereCollectsNothing()
    {
        Verify(
            !MethodOf(typeof(PlainClass), nameof(PlainClass.NoneAnywhere))
                .GetTestAttributes<UnrelatedAttribute>()
                .Any()
        );

        Verify(
            !ParameterOf(typeof(PlainClass), nameof(PlainClass.NoneAnywhere))
                .GetTestAttributes<UnrelatedAttribute>()
                .Any()
        );
    }

    /// <summary>
    /// Only the requested type. An unrelated attribute in the same scope must not be returned as
    /// one — <c>OfType</c> and the <c>is T</c> filter are what keep the two families honest.
    /// </summary>
    [VerifyTest]
    public void AnUnrelatedAttributeInTheSameScopeIsIgnored()
    {
        Verify(
            !MethodOf(typeof(DecoratedClass), nameof(DecoratedClass.MethodOnly))
                .GetTestAttributes<UnrelatedAttribute>()
                .Any()
        );
    }

    #endregion
}
