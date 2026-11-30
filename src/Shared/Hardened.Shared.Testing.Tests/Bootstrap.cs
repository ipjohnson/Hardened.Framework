using Hardened.Shared.Testing.Attributes;
using Hardened.Shared.Testing.Tests.Infrastructure;
using VerificationGlue.Mocks;

// The assembly rung of the three-level attribute chain. Several tests in this project assert that
// an attribute on a method or a class beats the same attribute declared here, so these are not
// incidental configuration — removing one turns the corresponding precedence test into a test of
// nothing, because both candidate answers become "not present".
[assembly: HardenedTestEntryPoint(typeof(AssemblyEntryPointModule))]
[assembly: EnvironmentName("assembly-environment")]
[assembly: EnvironmentValue("assembly-scoped-value", "from-assembly")]

// The mock library for DependencyModules' [Mock] where no [VerifyTest] supplies the mock: the
// ParameterInjectionTests drive TestParameterResolver over plain methods, and it asks the support
// attribute in scope. GenerateMock makes the one type those methods mock creatable by Type.
[assembly: VerificationGlueMockSupport]
[assembly: GenerateMock(typeof(IGreetingService))]
