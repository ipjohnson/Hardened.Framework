using System.Reflection;
using System.Runtime.CompilerServices;
using DependencyModules.Testing.Attributes.Interfaces;
using DependencyModules.Testing.Impl;

namespace Hardened.Testing.RunnerSeam;

/// <summary>
/// Installs a running-test provider in <see cref="CurrentTest.Provider"/> for a VerificationGlue
/// test project whose tests build no container. <c>LastResponse</c> and <c>Returns</c> are keyed on
/// it. VerificationGlue's generator installs its own provider only in a project where some test
/// builds a DependencyModules container, so a project that drives the harness directly links this
/// file with <c>&lt;Compile Include ... Link&gt;</c>.
/// </summary>
internal static class RunnerSeam
{
    [ModuleInitializer]
    internal static void Install() => CurrentTest.Provider ??= new RunningTestProvider();

    private sealed class RunningTestProvider : ICurrentTestProvider
    {
        private static VerificationGlue.Tests.TestContext? Running =>
            VerificationGlue.Tests.TestContext.Current is { IsRunning: true } running
                ? running
                : null;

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
