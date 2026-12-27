namespace WDE.PacketViewer.Extraction;

/// <summary>The times of drafts are not more exact than what the sniff shows.</summary>
public static class TimeRounding
{
    private const int StepMs = 500;

    public static int Down(int ms) => ms / StepMs * StepMs;
    public static int Up(int ms) => (ms + StepMs - 1) / StepMs * StepMs;
}
