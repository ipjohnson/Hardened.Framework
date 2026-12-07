using Hardened.Shared.Runtime.DependencyInjection;
using Hardened.Shared.Testing.Attributes;
using Hardened.Shared.Testing.Impl;
using Hardened.Shared.Testing.Tests.Infrastructure;

namespace Hardened.Shared.Testing.Tests.Attributes;

/// <summary>
/// <c>[HardenedTestEntryPoint]</c> can be declared on an assembly, a class or a method, and every
/// consumer of it — <c>Hardened.Web.Testing</c>'s <c>WebTestingAttribute</c> among them — finds it
/// through <see cref="AttributeUtility.GetTestAttribute{T}(System.Reflection.MethodInfo)"/>. These
/// pin which declaration that lookup answers with.
/// </summary>
/// <remarks>
/// The assembly rung comes from <c>[assembly: HardenedTestEntryPoint(typeof(AssemblyEntryPointModule))]</c>
/// in Bootstrap.cs. It is the one level a test cannot declare locally, which is exactly why it is
/// declared once for the whole project rather than mocked.
/// </remarks>
public partial class EntryPointResolutionTests
{
    private class InheritsTheAssemblyEntryPoint
    {
        public void Method() { }
    }

    [HardenedTestEntryPoint(typeof(ClassEntryPointModule))]
    private class DeclaresAClassEntryPoint
    {
        public void Method() { }

        [HardenedTestEntryPoint(typeof(MethodEntryPointModule))]
        public void MethodWithItsOwnEntryPoint() { }
    }

    [VerifyTest]
    public void AMethodWithNoNearerDeclarationGetsTheAssemblyEntryPoint()
    {
        var method = typeof(InheritsTheAssemblyEntryPoint).GetMethod(
            nameof(InheritsTheAssemblyEntryPoint.Method)
        )!;

        (method.GetTestAttribute<HardenedTestEntryPointAttribute>()?.EntryPoint)
            .Should()
            .Be(typeof(AssemblyEntryPointModule));
    }

    [VerifyTest]
    public void AClassEntryPointBeatsTheAssemblyEntryPoint()
    {
        var method = typeof(DeclaresAClassEntryPoint).GetMethod(
            nameof(DeclaresAClassEntryPoint.Method)
        )!;

        (method.GetTestAttribute<HardenedTestEntryPointAttribute>()?.EntryPoint)
            .Should()
            .Be(typeof(ClassEntryPointModule));
    }

    [VerifyTest]
    public void AMethodEntryPointBeatsBothTheClassAndTheAssembly()
    {
        var method = typeof(DeclaresAClassEntryPoint).GetMethod(
            nameof(DeclaresAClassEntryPoint.MethodWithItsOwnEntryPoint)
        )!;

        (method.GetTestAttribute<HardenedTestEntryPointAttribute>()?.EntryPoint)
            .Should()
            .Be(typeof(MethodEntryPointModule));
    }

    /// <summary>
    /// Lookup picks one. Module loading does not — <c>ModuleTestComposition</c> asks every
    /// <c>IDependencyModuleProvider</c> in scope for its module and loads all of them, so a method
    /// entry point adds to the assembly's registrations rather than replacing them. The two rules
    /// read alike and are not, so both are pinned.
    /// </summary>
    [VerifyTest]
    public void EveryDeclaredEntryPointIsStillVisibleToModuleLoading()
    {
        var method = typeof(DeclaresAClassEntryPoint).GetMethod(
            nameof(DeclaresAClassEntryPoint.MethodWithItsOwnEntryPoint)
        )!;

        var entryPoints = method
            .GetTestAttributes<HardenedTestEntryPointAttribute>()
            .Select(attribute => attribute.EntryPoint)
            .ToArray();

        entryPoints.Should().Contain(typeof(AssemblyEntryPointModule));
        entryPoints.Should().Contain(typeof(ClassEntryPointModule));
        entryPoints.Should().Contain(typeof(MethodEntryPointModule));
    }

    /// <summary>
    /// GetTestAttributes walks widest scope first, the reverse of the single-attribute lookup. That
    /// is what makes an assembly-level hook run before a method-level one of the same order.
    /// </summary>
    [VerifyTest]
    public void GetTestAttributesWalksWidestScopeFirst()
    {
        var method = typeof(DeclaresAClassEntryPoint).GetMethod(
            nameof(DeclaresAClassEntryPoint.MethodWithItsOwnEntryPoint)
        )!;

        var entryPoints = method
            .GetTestAttributes<HardenedTestEntryPointAttribute>()
            .Select(attribute => attribute.EntryPoint)
            .ToArray();

        entryPoints
            .Should()
            .Equal([
                typeof(AssemblyEntryPointModule),
                typeof(ClassEntryPointModule),
                typeof(MethodEntryPointModule),
            ]);
    }

    [VerifyTest]
    public void GetModuleLoadsTheDeclaredEntryPointFirstAndThenTheCoreModule()
    {
        var attribute = new HardenedTestEntryPointAttribute(typeof(AssemblyEntryPointModule));

        var modules = attribute.GetModule().GetModules().ToArray();

        modules.Should().HaveCount(2);
        modules[0].Should().BeOfType<AssemblyEntryPointModule>();
        modules[1].Should().BeOfType<HardenedCoreModule>();
    }

    [VerifyTest]
    public void GetModuleBuildsANewEntryPointEachTimeItIsAsked()
    {
        var attribute = new HardenedTestEntryPointAttribute(typeof(AssemblyEntryPointModule));

        attribute
            .GetModule()
            .GetModules()
            .First()
            .Should()
            .NotBeSameAs(attribute.GetModule().GetModules().First());
    }
}
