using System.Reflection;
using System.Text.Json;
using DependencyModules.Testing.Attributes.Interfaces;
using DependencyModules.Testing.Impl;
using Hardened.Shared.Testing.Attributes;
using Hardened.Shared.Testing.Tests.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Hardened.Shared.Testing.Tests;

/// <summary>
/// The running-test seam as the harness reads it: what the runner's provider answers, and the
/// logger the entry point attribute registers with a provider installed and without one.
/// </summary>
/// <remarks>
/// <para>
/// VerificationGlue's generated code installs its provider in <see cref="CurrentTest.Provider"/>
/// when none is set, so the tests here need nothing of their own to have one.
/// </para>
/// <para>
/// The provider is process-wide, and two tests here replace it. Their group starts after every test
/// of the default group has finished and runs one test at a time, so nothing else in the assembly
/// runs while one of them holds the seam: under xUnit another class once installed its provider
/// inside the window one of them had opened, and the container it built for the no-runner case
/// came out with a logger provider after all.
/// </para>
/// </remarks>
[ScheduleGroup(SeamGroup, MaxParallel = 1)]
[RunAfter("default")]
public partial class CurrentTestTests
{
    private const string SeamGroup = "the running-test seam";

    [VerifyTest]
    public void InsideATestTheRunnersProviderNamesIt(TestContext context)
    {
        CurrentTest.Provider.Should().NotBeNull();
        CurrentTest.Key.Should().BeSameAs(context);
        CurrentTest.Assembly.Should().Be(typeof(CurrentTestTests).Assembly);
        CurrentTest.DisplayName.Should().Contain(nameof(InsideATestTheRunnersProviderNamesIt));
    }

    /// <summary>
    /// With no runner package loaded - the entry point attribute driven from a test of its own -
    /// the attribute registers no logger provider rather than a console one nobody reads.
    /// </summary>
    [VerifyTest]
    public void WithNoProviderNoLoggerProviderIsRegistered()
    {
        var installed = CurrentTest.Provider;

        CurrentTest.Provider = null;

        try
        {
            var collection = new ServiceCollection();

            new HardenedTestEntryPointAttribute(
                typeof(AssemblyEntryPointModule)
            ).SetupServiceCollection(
                FakeTestMethodContext.For<Target>(nameof(Target.Method)),
                collection
            );

            collection
                .Any(descriptor => descriptor.ServiceType == typeof(ILoggerProvider))
                .Should()
                .BeFalse();
        }
        finally
        {
            CurrentTest.Provider = installed;
        }
    }

    /// <summary>
    /// The application's log reaches the running test's output through the installed provider,
    /// one JSON record per entry.
    /// </summary>
    [VerifyTest]
    public void WithAProviderTheApplicationsLogIsWrittenToTheTestOutputAsJson()
    {
        var installed = CurrentTest.Provider;
        var fake = new RecordingProvider();

        CurrentTest.Provider = fake;

        try
        {
            var collection = new ServiceCollection();

            new HardenedTestEntryPointAttribute(
                typeof(AssemblyEntryPointModule)
            ).SetupServiceCollection(
                FakeTestMethodContext.For<Target>(nameof(Target.Method)),
                collection
            );

            using var provider = collection.BuildServiceProvider();

            provider
                .GetRequiredService<ILogger<CurrentTestTests>>()
                .LogWarning("Order {OrderId} rejected", 42);

            using var entry = JsonDocument.Parse(Single(fake.Lines));

            entry
                .RootElement.GetProperty("logger")
                .GetString()
                .Should()
                .Be(typeof(CurrentTestTests).FullName);
            entry.RootElement.GetProperty("logLevel").GetString().Should().Be("Warning");
            entry.RootElement.GetProperty("message").GetString().Should().Be("Order 42 rejected");
        }
        finally
        {
            CurrentTest.Provider = installed;
        }
    }

    private class Target
    {
        public void Method() { }
    }

    private sealed class RecordingProvider : ICurrentTestProvider
    {
        public List<string> Lines { get; } = [];

        public object? Key { get; } = new();

        public string? DisplayName => "a test";

        public Assembly? Assembly => typeof(CurrentTestTests).Assembly;

        public bool TryWriteLine(string message)
        {
            Lines.Add(message);

            return true;
        }
    }
}
