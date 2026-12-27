using System.Diagnostics;
using Hardened.Shared.Runtime.Collections;

namespace Hardened.Shared.Runtime.Tests.Collections;

/// <summary>
/// Two threads per core borrow and return in a tight loop, and each marks the item it holds. Each
/// reservation is disposed twice, so a second dispose can land after another thread has borrowed
/// the same item. The test needs every core to itself to make the interleavings it looks for, so
/// its group runs alone.
/// </summary>
[ScheduleGroup("item-pool-race", MaxParallel = 1, Exclusive = true)]
public class ItemPoolRaceTests
{
    private static readonly TimeSpan Duration = TimeSpan.FromSeconds(3);

    [VerifyTest]
    public void NoPooledItemIsHeldByTwoCallersAtOnce()
    {
        using var pool = new ItemPool<Holder>(() => new Holder(), _ => { });
        var collisions = 0;
        var stopwatch = Stopwatch.StartNew();

        var threads = Enumerable
            .Range(0, Environment.ProcessorCount * 2)
            .Select(_ => new Thread(() =>
            {
                while (stopwatch.Elapsed < Duration && Volatile.Read(ref collisions) == 0)
                {
                    var reservation = pool.Get();

                    if (Interlocked.Exchange(ref reservation.Item.Held, 1) != 0)
                    {
                        Interlocked.Increment(ref collisions);
                    }

                    Thread.SpinWait(8);

                    Volatile.Write(ref reservation.Item.Held, 0);

                    reservation.Dispose();
                    reservation.Dispose();
                }
            }))
            .ToArray();

        foreach (var thread in threads)
        {
            thread.Start();
        }

        foreach (var thread in threads)
        {
            thread.Join();
        }

        collisions.Should().Be(0);
    }

    private sealed class Holder
    {
        public int Held;
    }
}
