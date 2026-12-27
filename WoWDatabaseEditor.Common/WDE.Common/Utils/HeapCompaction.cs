using System;
using System.Runtime;
using System.Threading;
using System.Threading.Tasks;

namespace WDE.Common.Utils;

/// <summary>
/// Gives the memory of big things which are gone (a sniff, a map) back to the system. While the 3D view is open the
/// runtime doesn't compact the heap by itself, because it stops all threads for that: the holes stay, gigabytes of
/// them after a few sniffs. So it is done at moments when a stop is not in the way.
/// </summary>
public static class HeapCompaction
{
    private const long WorthStopping = 1L << 30;
    // who closes something still holds it for a moment, and a collection next to the other threads takes a while
    private static readonly TimeSpan StepTime = TimeSpan.FromSeconds(2);
    private static int requests;

    /// <summary>Something big was closed. Many calls at once make one compaction.</summary>
    public static void RequestSoon()
    {
        int request = Interlocked.Increment(ref requests);
        Task.Run(async () =>
        {
            // what has a finalizer is free only the second time
            for (int i = 0; i < 2; ++i)
            {
                await Task.Delay(StepTime);
                if (request != Volatile.Read(ref requests))
                    return;
                GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, false);
            }
            await Task.Delay(StepTime);
            CompactIfWorthIt();
        });
    }

    /// <summary>Stops everything for up to a second when there is much to win. Call it when nobody would notice.</summary>
    public static void CompactIfWorthIt()
    {
        if (GC.GetGCMemoryInfo(GCKind.Any).TotalCommittedBytes - GC.GetTotalMemory(false) < WorthStopping)
            return;
        GCSettings.LargeObjectHeapCompactionMode = GCLargeObjectHeapCompactionMode.CompactOnce;
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, true, true);
    }
}
