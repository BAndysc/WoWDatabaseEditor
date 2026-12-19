using System;
using System.Runtime.CompilerServices;

namespace WDE.ClientData.Test;

public static class Allocations
{
    /// <summary>Bytes the work allocates on this thread. Measured in its own method: inlined into the test, the JIT
    /// moved the assert's box of the expected value between the two reads and the test saw 24 bytes.</summary>
    [MethodImpl(MethodImplOptions.NoInlining)]
    public static long Of(Action work)
    {
        var before = GC.GetAllocatedBytesForCurrentThread();
        work();
        return GC.GetAllocatedBytesForCurrentThread() - before;
    }
}
