namespace WDE.PacketViewer.Extraction;

/// <summary>Times and parts as they are compared and shown in notes.</summary>
public static class Amounts
{
    public const int MsPerSecond = 1000;
    private const int Hundred = 100;

    /// <returns>e.g. "3.5 s"</returns>
    public static string Seconds(this int milliseconds) => $"{milliseconds / (float)MsPerSecond:0.#} s";

    /// <returns>e.g. "3.5 s"</returns>
    public static string Seconds(this long milliseconds) => $"{milliseconds / (float)MsPerSecond:0.#} s";

    /// <summary>Exact, without a division: 2 of 3 are at least 66 percent, but not 67.</summary>
    public static bool IsAtLeast(long part, long all, int percent) => part * Hundred >= all * percent;

    /// <returns>rounded down, null = nothing was counted</returns>
    public static int? Percent(int part, int all) => all == 0 ? null : part * Hundred / all;
}
