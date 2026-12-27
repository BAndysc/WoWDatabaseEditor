using NUnit.Framework;
using TheEngine.Utils;

namespace TheEngine.Test.Utils;

public class PresentThrottleTests
{
    private const double Refresh = 1000.0 / 60;

    // a display of 60 Hz and frames which make it only when the work of the CPU and of the GPU overlap
    private static int SlowFrames(PresentThrottle throttle, int frames, double saidPeriod)
    {
        int slow = 0;
        for (int i = 0; i < frames; ++i)
        {
            bool misses = throttle.MaxPendingPresents == 0;
            if (misses)
                slow++;
            throttle.OnFrame(misses ? Refresh * 2 : Refresh, saidPeriod);
        }
        return slow;
    }

    [Test]
    public void FramesWhichFitKeepTheQueueEmpty()
    {
        var throttle = new PresentThrottle();
        for (int i = 0; i < 1000; ++i)
        {
            throttle.OnFrame(Refresh, Refresh);
            Assert.AreEqual(0, throttle.MaxPendingPresents);
        }
    }

    [Test]
    public void DoesNotStayAtHalfOfTheRefreshRate()
    {
        // a minute: a few frames to notice it and to try again, less and less often
        Assert.LessOrEqual(SlowFrames(new PresentThrottle(), 3600, Refresh), 30);
    }

    [Test]
    public void LearnsTheRefreshOfADisplayWhichDoesNotTellIt()
    {
        var throttle = new PresentThrottle();
        for (int i = 0; i < 30; ++i)
            throttle.OnFrame(Refresh, 0);
        Assert.LessOrEqual(SlowFrames(throttle, 3600, 0), 30);
    }

    [Test]
    public void GoesBackWhenFramesFitAgain()
    {
        var throttle = new PresentThrottle();
        SlowFrames(throttle, 100, Refresh);
        Assert.AreEqual(1, throttle.MaxPendingPresents);
        for (int i = 0; i < 300; ++i)
            throttle.OnFrame(Refresh, Refresh);
        Assert.AreEqual(0, throttle.MaxPendingPresents);
    }

    [Test]
    public void LoadingIsNotAMissedRefresh()
    {
        var throttle = new PresentThrottle();
        for (int i = 0; i < 50; ++i)
            throttle.OnFrame(400, Refresh);
        Assert.AreEqual(0, throttle.MaxPendingPresents);
    }
}
