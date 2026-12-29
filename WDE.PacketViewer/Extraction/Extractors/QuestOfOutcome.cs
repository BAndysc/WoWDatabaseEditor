using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>What looks like a chance can be the player's quest: one thing happens while the player has it, and another one before and after.</summary>
public static class QuestOfOutcome
{
    /// <summary>Of each outcome: less can be chance.</summary>
    private const int LeastTimes = 2;

    /// <param name="events">of the sniff</param>
    /// <param name="packets">of the outcome</param>
    /// <param name="others">the packets of the other outcomes</param>
    /// <returns>the only quest which the player had each time, and never with the others. null = there is none, or there are several</returns>
    public static uint? Find(IReadOnlyList<SniffEvent> events, IReadOnlyList<int> packets, IReadOnlyList<int> others)
    {
        if (packets.Count < LeastTimes || others.Count < LeastTimes)
            return null;
        var (first, last) = (packets.Min(), packets.Max());
        uint? found = null;
        foreach (var accepted in events)
        {
            if (accepted.Packet > first)
                break;
            if (accepted is not { Type: SniffEventType.QuestAccept, Quest: { } quest })
                continue;
            var end = events.FirstOrDefault(e => e.Packet > accepted.Packet && e.Quest == quest && e.Type == SniffEventType.QuestReward)?.Packet ?? int.MaxValue;
            if (last > end || others.Any(o => o > accepted.Packet && o < end))
                continue;
            if (found != null)
                return null;
            found = quest;
        }
        return found;
    }
}
