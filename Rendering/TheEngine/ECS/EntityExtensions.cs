using System.Runtime.CompilerServices;
using TheEngine.Utils;

namespace TheEngine.ECS;

public static partial class EntityExtensions
{
    public delegate void ForEachThreadDelegate(object? data, object? data2, int threadIndex, int start, int end);

    // keeping them static to avoid allocations in closure below
    private static int threads = Environment.ProcessorCount;
    private static int perThread;
    private static ForEachThreadDelegate work;
    private static int totalWork;
    private static object? workData;
    private static object? workData2;
    private static unsafe void* jobPtr;

    public static int ParallelThreads = threads;
    // Jobs over fewer entities than this run on the calling thread. Fork-joining the pool costs a
    // roughly fixed ~100 us per job (waking the workers and waiting for the slowest one; measured on
    // an 8-vCPU VM), while these per-entity passes cost ~2-50 ns per entity: below ~15k entities the
    // sync costs more than the work it spreads (e.g. a 4096-entity pass took 115-340 us parallel vs
    // 9-40 us inline). Northrend at max view distance, Dalaran: 10.8 -> 9.1 ms per frame.
    private const int ParallelThreshold = 16384;

    // this method is not thread safe!
    private static void RunThreads(int start, int total, object? data, object? data2, ForEachThreadDelegate action)
    {
        //if (total < threads * 400)
        //    threads = Math.Clamp(total / 400, 1, threads);
        perThread = total / threads;
        work = action;
        totalWork = total;
        workData = data;
        workData2 = data2;

        if (total < ParallelThreshold)
        {
            action(data, data2, 0, 0, total);
        }
        else
        {
            NaiveThreadPool.Pool.InvokeParallel(static i =>
            {
                var thisPerThread = perThread;
                var thisStart = i * perThread;
                if (i == threads - 1)
                    thisPerThread = totalWork - thisStart;

                if (thisPerThread == 0)
                    return;

                work(workData, workData2, i, thisStart, thisStart + thisPerThread);
            }, threads);
        }

        workData = null;
        workData2 = null;
        work = null!;
    }

    public static unsafe void RunThreads<T>(int start, int total, ref T job) where T : IParallelJob
    {
        //if (total < threads * 400)
        //    threads = Math.Clamp(total / 400, 1, threads);
        perThread = total / threads;
        totalWork = total;

        if (total < ParallelThreshold)
        {
            job.Execute(0, 0, total);
        }
        else
        {
            jobPtr = Unsafe.AsPointer(ref job);

            NaiveThreadPool.Pool.InvokeParallel(static i =>
            {
                ref T j = ref Unsafe.AsRef<T>(jobPtr);

                var thisPerThread = perThread;
                var thisStart = i * perThread;
                if (i == threads - 1)
                    thisPerThread = totalWork - thisStart;

                if (thisPerThread == 0)
                    return;

                j.Execute(i, thisStart,thisStart + thisPerThread);
            }, threads);

            jobPtr = null;
        }
    }
}