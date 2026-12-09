namespace Hardened.Gcp.CloudRun.Runtime.Tests;

/// <summary>
/// The <c>[ScheduleGroup]</c> of every test that sets an environment variable the runtime reads.
/// </summary>
/// <remarks>
/// The environment is process-wide, and every test runs in parallel. A <c>CloudRunTransportInfo</c>
/// built in another test while <c>K_SERVICE</c> is set would read it, so the group is exclusive:
/// no other test runs while one of its tests does.
/// </remarks>
internal static class ProcessEnvironment
{
    public const string Group = "process environment";
}
