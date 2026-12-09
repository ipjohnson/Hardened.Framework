using System.Reflection;
using System.Runtime.CompilerServices;
using DependencyModules.Testing.Attributes.Interfaces;
using DependencyModules.Testing.Impl;

namespace Hardened.Kiota.Testing.Tests;

/// <summary>
/// Installs DependencyModules' running-test seam for this assembly's tests, which the client
/// assertions read to find the routes the assembly named. VerificationGlue generates this
/// registration only for an assembly in which a test has a module container, and these tests drive
/// the harness directly and declare none. Hardened.Refit.Testing.Tests compiles this file too.
/// </summary>
internal static class RunnerSeam
{
    [ModuleInitializer]
    internal static void Install() => CurrentTest.Provider ??= new RunningTest();

    private sealed class RunningTest : ICurrentTestProvider
    {
        private static TestContext? Running =>
            TestContext.Current is { IsRunning: true } running ? running : null;

        public object? Key => Running;

        public string? DisplayName => Running?.DisplayName;

        public Assembly? Assembly => Running?.TestClass.Assembly;

        public bool TryWriteLine(string message)
        {
            if (Running is not { } running)
            {
                return false;
            }

            running.Output.WriteLine(message);
            return true;
        }
    }
}
