using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>Finds the creatures and objects which are only there: they come, go, walk and gesture, and nobody does something with them.</summary>
public static class SniffCrowd
{
    private const int AtOnceMs = 100;

    /// <param name="events">of the range</param>
    /// <param name="summons">the guids of what somebody summoned: that is no part of the crowd when it appears</param>
    /// <returns>the events without the ones of the crowd</returns>
    public static List<SniffEvent> LeaveOut(IReadOnlyList<SniffEvent> events, IReadOnlySet<string> summons)
    {
        var important = new HashSet<string>();
        var appeared = new Dictionary<string, long>();
        foreach (var e in events)
        {
            if (e is { Type: SniffEventType.Spawn or SniffEventType.InRange, Guid: { } comes })
                appeared[comes] = e.TimeMs;
            // (it had the aura before the player saw it)
            if (e is { Type: SniffEventType.AuraApplied, Guid: { } has } && appeared.TryGetValue(has, out var at) && e.TimeMs - at <= AtOnceMs)
                continue;
            if (e.Guid != null && (!IsOfAnybody(e) || e.Type == SniffEventType.Spawn && summons.Contains(e.Guid)))
                important.Add(e.Guid);
            if (e.Target != null)
                important.Add(e.Target);
            if (e.Targets != null)
                important.UnionWith(e.Targets);
        }
        return events.Where(e => e.Guid == null || important.Contains(e.Guid)).ToList();
    }

    /// <summary>Who does nothing else is no part of anything.</summary>
    private static bool IsOfAnybody(SniffEvent e) => e.Type switch
    {
        SniffEventType.Spawn or SniffEventType.InRange or SniffEventType.OutOfRange or SniffEventType.Despawn or SniffEventType.MoveRandom or SniffEventType.Move or SniffEventType.Turn or SniffEventType.Emote => true,
        SniffEventType.EmoteState or SniffEventType.StandState or SniffEventType.QuestMark => true,
        SniffEventType.AuraApplied or SniffEventType.AuraRemoved => e.Target == null || e.Target == e.Guid,
        _ => false
    };
}
