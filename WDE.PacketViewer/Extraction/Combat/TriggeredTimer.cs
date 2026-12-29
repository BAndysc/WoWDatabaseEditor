using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A script can cast a spell as triggered on a timer: the packets mark it like the effect of another spell, but nothing else explains it.</summary>
internal static class TriggeredTimer
{
    private const int MinPauses = 5;
    /// <summary>In milliseconds: what comes faster is a tick of something.</summary>
    private const int MinPauseMs = 3000;
    /// <summary>In percent of the pauses, and how far from the median they are.</summary>
    private const int MostPauses = 75, UsualSpread = 25;

    /// <param name="pauses">between the casts of one creature in one fight, in milliseconds</param>
    /// <returns>the usual pauses, null = they are not regular</returns>
    public static TimeRange? Of(IReadOnlyList<int> pauses)
    {
        if (pauses.Count < MinPauses || CombatTimes.Median(pauses) is var median && median < MinPauseMs)
            return null;
        var usual = pauses.Where(p => p * 100L >= median * (100L - UsualSpread) && p * 100L <= median * (100L + UsualSpread)).ToList();
        return Amounts.IsAtLeast(usual.Count, pauses.Count, MostPauses) ? TimeRange.Of(usual) : null;
    }
}
