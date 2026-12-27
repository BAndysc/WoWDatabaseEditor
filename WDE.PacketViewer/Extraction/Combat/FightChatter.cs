using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>What a creature says again and again in its fights, one line of many each time.</summary>
public static class FightChatter
{
    /// <summary>With fewer pauses nothing tells that a timer makes them.</summary>
    private const int EnoughPauses = 3;
    /// <summary>The longest pause of a timer is up to so many times the shortest one.</summary>
    private const int MaxSpread = 2;
    /// <summary>Two lines right after each other are a talk.</summary>
    private const int ShortestPauseMs = 4000;

    /// <param name="entry">who speaks</param>
    /// <param name="fights">with their lines</param>
    /// <param name="explained">the lines which something else makes, e.g. a spell</param>
    /// <returns>null = there is no such timer</returns>
    public static CombatLine? Find(uint entry, IReadOnlyList<Fight> fights, IReadOnlySet<string> explained)
    {
        List<int> first = [], pauses = [];
        var said = new List<SniffEvent>();
        foreach (var fight in fights)
        {
            long? last = null;
            foreach (var line in fight.Lines)
            {
                if (explained.Contains(line.Text!))
                    continue;
                said.Add(line);
                if (last is { } before)
                    pauses.Add((int)(line.TimeMs - before));
                else if (fight.StartMs is { } start)
                    first.Add((int)(line.TimeMs - start));
                last = line.TimeMs;
            }
        }
        if (pauses.Count < EnoughPauses || pauses.Min() < ShortestPauseMs || pauses.Max() > pauses.Min() * MaxSpread)
            return null;
        var lines = said.GroupBy(line => line.Text).OrderByDescending(same => same.Count()).Select(same => same.First());
        return new CombatLine(CombatCast.Timed, CombatSpell.Always, 0, SceneStep.Saying(entry, lines)) { Timer = new LineTimer(first.Count > 0 ? first : pauses, pauses) };
    }
}
