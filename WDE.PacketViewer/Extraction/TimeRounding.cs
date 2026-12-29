namespace WDE.PacketViewer.Extraction;

/// <summary>The times of drafts are not more exact than what the sniff shows.</summary>
public static class TimeRounding
{
    private const int StepMs = 500;

    public static int Down(int ms) => ms / StepMs * StepMs;
    /// <summary>What comes sooner after something is done together with it: the server updates its scripts only some times a second.</summary>
    public const int TogetherMs = 250;

    /// <summary>What a script waits for it.</summary>
    public static long Pause(long ms) => ms < TogetherMs ? 0 : Nearest(ms);
    public static long Nearest(long ms) => (ms + StepMs / 2) / StepMs * StepMs;
    public static int Up(int ms) => (ms + StepMs - 1) / StepMs * StepMs;
}
