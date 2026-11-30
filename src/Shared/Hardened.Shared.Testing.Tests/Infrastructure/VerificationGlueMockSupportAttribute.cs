using DependencyModules.Testing.Attributes.Interfaces;
using VerificationGlue.Mocks;

namespace Hardened.Shared.Testing.Tests.Infrastructure;

/// <summary>
/// Gives DependencyModules' <c>[Mock]</c> a VerificationGlue mock when DependencyModules, rather
/// than VerificationGlue, builds the container.
/// </summary>
/// <remarks>
/// A <c>[VerifyTest]</c> parameter never reaches this: VerificationGlue registers its own mock and
/// does not ask the support attribute. A test that drives <c>TestParameterResolver</c> over a
/// method of its own does, and DependencyModules ships no support attribute for VerificationGlue.
/// <see cref="MockRegistry.Create"/> finds only a mock the generator wrote, so each type it is asked
/// for needs a <c>Mock.Of&lt;T&gt;()</c> call site or an <c>[assembly: GenerateMock]</c>.
/// </remarks>
[AttributeUsage(AttributeTargets.Assembly)]
public sealed class VerificationGlueMockSupportAttribute : Attribute, IMockSupportAttribute
{
    public object ProvideMock(Type type) => MockRegistry.Create(type);
}
