using System;

namespace WDE.PacketViewer.Extraction;

/// <summary>Times and parts as they are compared and shown in notes.</summary>
public static class Amounts
{
    public const int MsPerSecond = 1000;
    private const int Hundred = 100, Third = 3, RoundTo = 5;

    /// <returns>e.g. "3.5 s"</returns>
    public static string Seconds(this int milliseconds) => $"{milliseconds / (float)MsPerSecond:0.#} s";

    /// <returns>e.g. "3.5 s"</returns>
    public static string Seconds(this long milliseconds) => $"{milliseconds / (float)MsPerSecond:0.#} s";

    /// <returns>e.g. "once" or "3 times"</returns>
    public static string Times(this int count) => count == 1 ? "once" : $"{count} times";

    /// <returns>e.g. "1 line" or "3 lines"</returns>
    public static string Lines(this int count) => count == 1 ? "1 line" : $"{count} lines";

    /// <returns>e.g. "1 creature" or "3 creatures"</returns>
    public static string Creatures(this int count) => count == 1 ? "1 creature" : $"{count} creatures";

    /// <summary>Exact, without a division: 2 of 3 are at least 66 percent, but not 67.</summary>
    public static bool IsAtLeast(long part, long all, int percent) => part * Hundred >= all * percent;

    /// <summary>Exact, as thirds are no whole percents.</summary>
    public static bool IsMoreThanThird(long part, long all) => part * Third > all;

    /// <returns>a round chance or health for a script: nobody writes 43 percent</returns>
    public static int RoundPercent(float percent) => Math.Clamp((int)MathF.Round(percent / RoundTo) * RoundTo, RoundTo, Hundred);

    /// <summary>The next higher one.</summary>
    public static int RoundPercentUp(float percent) => (int)MathF.Ceiling(percent / RoundTo) * RoundTo;

    /// <returns>rounded down, null = nothing was counted</returns>
    public static int? Percent(int part, int all) => all == 0 ? null : part * Hundred / all;
}
