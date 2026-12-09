using System.Diagnostics;

namespace Hardened.Aws.DynamoDbClient.Tests;

/// <summary>
/// The skip condition of a test that needs a Docker daemon: <c>[SkipWhen&lt;NoDockerDaemon&gt;]</c>.
///
/// <para>
/// A machine without a daemon reports these tests as skipped, with the reason below, rather than as
/// failed with a socket error. CI fails a run with any skipped test, so a runner that lost its daemon
/// still fails.
/// </para>
///
/// <para>
/// This is the repository's one pattern for an external requirement. A second test needing Docker
/// uses this condition rather than inventing its own detection.
/// </para>
/// </summary>
public sealed class NoDockerDaemon
{
    private static readonly Lazy<bool> Available = new(
        Detect,
        LazyThreadSafetyMode.ExecutionAndPublication
    );

    public static bool Skip => !Available.Value;

    public static string Description =>
        "This test runs DynamoDB Local in a container and no Docker daemon answered `docker info`.";

    private static bool Detect()
    {
        try
        {
            // `docker info` talks to the daemon, unlike `docker version`, which answers from the
            // client alone and so reports success with nothing running.
            using var probe = Process.Start(
                new ProcessStartInfo("docker", "info")
                {
                    RedirectStandardOutput = true,
                    RedirectStandardError = true,
                }
            );

            if (probe is null)
            {
                return false;
            }

            if (!probe.WaitForExit(milliseconds: 15_000))
            {
                probe.Kill(entireProcessTree: true);

                return false;
            }

            return probe.ExitCode == 0;
        }
        catch (Exception)
        {
            // Docker is not on the path, or cannot be run. Either way there is no daemon to use.
            return false;
        }
    }
}
