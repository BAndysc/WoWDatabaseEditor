using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>What creatures do each time after they answered to a hit, e.g. who is healed stands up, says thanks, walks off and is gone.</summary>
/// <param name="Stands">the new stand state and the one before, null = it stays as it is</param>
/// <param name="WalksAfterMs">from the line, null = it stays there</param>
/// <param name="Gone">from the line to the despawn, null = it stays. It can be the end of a way, so each time another one</param>
/// <param name="Times">it was seen so many times</param>
public sealed record Aftermath(PoseChange? Stands, int? WalksAfterMs, TimeRange? Gone, int Times)
{
    /// <summary>What comes later has another reason.</summary>
    private const int LatestMs = 12000;
    /// <summary>The state changes with the hit, also a moment before the line.</summary>
    private const int BeforeMs = 1500;
    /// <summary>It begins to walk and speaks in the same moment.</summary>
    private const int WalksBeforeMs = 500;
    /// <summary>In percent of the answers.</summary>
    private const int NearlyEach = 80;
    private const int LeastTimes = 3;
    /// <summary>Between the shortest and the longest time.</summary>
    private const int SameTimeMs = 3000;

    /// <summary>One answer.</summary>
    /// <param name="Events">all of the creature</param>
    /// <param name="Line">with which it answers</param>
    public readonly record struct Answer(IReadOnlyList<SniffEvent> Events, SniffEvent Line);

    /// <returns>null = nothing comes after nearly each of them</returns>
    public static Aftermath? Find(IReadOnlyList<Answer> answers)
    {
        // (a creature answers once: what comes after its last line)
        var last = answers.GroupBy(a => a.Line.Guid).Select(g => g.MaxBy(a => a.Line.TimeMs)).ToList();
        if (last.Count < LeastTimes)
            return null;
        List<PoseChange> poses = [];
        List<int> walks = [], gone = [];
        foreach (var (events, line) in last)
        {
            var next = events.Where(e => e.TimeMs >= line.TimeMs - BeforeMs && e.TimeMs <= line.TimeMs + LatestMs).ToList();
            if (next.Find(e => e.Type == SniffEventType.StandState) is { } pose)
                poses.Add(new PoseChange(pose.Id ?? 0, (uint)(pose.OldValue ?? 0)));
            if (next.Find(e => e.Type == SniffEventType.Move && e.TimeMs >= line.TimeMs - WalksBeforeMs) is { } walk)
                walks.Add((int)long.Max(0, walk.TimeMs - line.TimeMs));
            if (next.Find(e => e.Type == SniffEventType.Despawn && e.TimeMs >= line.TimeMs) is { } end)
                gone.Add((int)(end.TimeMs - line.TimeMs));
        }
        PoseChange? usual = poses.Count > 0 && poses.GroupBy(p => p).MaxBy(g => g.Count()) is { } most && Amounts.IsAtLeast(most.Count(), last.Count, NearlyEach) ? most.Key : null;
        var result = new Aftermath(usual, UsualOf(walks, last.Count), Amounts.IsAtLeast(gone.Count, last.Count, NearlyEach) ? TimeRange.Of(gone) : null, last.Count);
        return result is { Stands: null, WalksAfterMs: null, Gone: null } ? null : result;
    }

    private static int? UsualOf(List<int> times, int answers) =>
        Amounts.IsAtLeast(times.Count, answers, NearlyEach) && times.Max() - times.Min() <= SameTimeMs ? CombatTimes.Median(times) : null;
}

/// <param name="To">the stand state</param>
/// <param name="From">the one before</param>
public readonly record struct PoseChange(uint To, uint From);
