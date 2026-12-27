namespace TheEngine.Utils;

/// <summary>
/// Decides how many finished frames may wait for the display when it paces the rendering. With none the input is the
/// freshest, but then the work of the CPU and of the GPU do not overlap: when both together do not fit in one refresh,
/// every second refresh is missed (30 fps on a 60 Hz display although each of them alone would make it). In that case
/// one frame may wait, and going back is tried later: the more often that fails, the later.
/// </summary>
internal sealed class PresentThrottle
{
    private const int WindowFrames = 60;
    private const int MissesToRelax = 6;
    private const int FirstRelaxedFrames = 240;
    private const int LongestRelaxedFrames = 60 * 60;

    private double estimatedPeriodMs;
    private int misses;
    private int framesInWindow;
    private int relaxedFramesLeft;
    private int nextRelaxedFrames = FirstRelaxedFrames;

    public int MaxPendingPresents => relaxedFramesLeft > 0 ? 1 : 0;

    /// <param name="intervalMs">the time since the previous frame</param>
    /// <param name="refreshPeriodMs">what the display says, 0 = not known: then the shortest intervals tell it</param>
    public void OnFrame(double intervalMs, double refreshPeriodMs)
    {
        if (relaxedFramesLeft > 0)
            relaxedFramesLeft--;
        if (intervalMs is <= 2 or >= 100)
            return; // a hidden window, loading, a debugger: says nothing about the pace

        if (refreshPeriodMs <= 0)
        {
            // an interval longer than the refresh is a missed one and not a slower display, so the estimate follows
            // the short ones and only creeps up (a window moved to a slower display)
            estimatedPeriodMs = estimatedPeriodMs == 0 || intervalMs < estimatedPeriodMs
                ? intervalMs
                : Math.Min(estimatedPeriodMs * 1.0005, intervalMs);
            refreshPeriodMs = estimatedPeriodMs;
        }

        if (relaxedFramesLeft > 0)
            return;

        if (intervalMs >= refreshPeriodMs * 1.4)
            misses++;
        framesInWindow++;
        if (misses >= MissesToRelax)
        {
            relaxedFramesLeft = nextRelaxedFrames;
            nextRelaxedFrames = Math.Min(nextRelaxedFrames * 2, LongestRelaxedFrames);
        }
        else if (framesInWindow >= WindowFrames)
            nextRelaxedFrames = FirstRelaxedFrames;
        else
            return;
        misses = framesInWindow = 0;
    }
}
