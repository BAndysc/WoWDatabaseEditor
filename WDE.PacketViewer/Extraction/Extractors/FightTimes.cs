using System;
using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>When a creature was in a fight. An end of long.MaxValue = it did not end.</summary>
internal readonly record struct FightTime(long StartMs, long EndMs, bool IsDeath)
{
    /// <summary>A line this close to a fight or a death is the one of the fight.</summary>
    private const int CombatLineTime = 3000;

    /// <summary>What is said then belongs to the fight, also right before and after it.</summary>
    public bool Has(long time) => time >= StartMs - CombatLineTime && (EndMs == long.MaxValue || time <= EndMs + (IsCharm ? 0 : CombatLineTime));

    /// <summary>The player took control of it: what it does from then on is an answer to that.</summary>
    public bool IsCharm { get; init; }
}

/// <summary>When everybody of a sniff was in a fight.</summary>
internal sealed class FightTimes
{
    private readonly Dictionary<string, List<FightTime>> ofUnits = new();

    /// <summary>The client is told who controls a creature with its next update, which can come after the first line.</summary>
    private const int ToldLaterMs = 1000;

    /// <param name="events">of the sniff</param>
    /// <param name="objects">of the sniff, null = it does not matter who charmed them</param>
    public FightTimes(IReadOnlyList<SniffEvent> events, IEnumerable<SniffObjectInfo>? objects = null)
    {
        foreach (var e in events)
        {
            if (e.Guid == null || e.Type is not (SniffEventType.CombatEnter or SniffEventType.CombatExit or SniffEventType.Death))
                continue;
            if (!ofUnits.TryGetValue(e.Guid, out var list))
                list = ofUnits[e.Guid] = [];
            if (e.Type == SniffEventType.CombatEnter)
                list.Add(new FightTime(e.TimeMs, long.MaxValue, false));
            else if (list.Count > 0 && list[^1].EndMs == long.MaxValue)
                list[^1] = list[^1] with { EndMs = e.TimeMs, IsDeath = e.Type == SniffEventType.Death };
            else
                list.Add(new FightTime(e.TimeMs, e.TimeMs, e.Type == SniffEventType.Death));
        }
        foreach (var info in objects ?? [])
            if (info.Controlled.Count > 0 && ofUnits.TryGetValue(info.Guid, out var fights))
                foreach (var time in info.Controlled)
                    if (fights.FindIndex(f => f.StartMs < time.FromMs && f.EndMs >= time.FromMs && !f.IsDeath) is >= 0 and var charmed)
                        fights[charmed] = fights[charmed] with { EndMs = Math.Max(fights[charmed].StartMs, time.FromMs - ToldLaterMs), IsCharm = true };
    }

    public IReadOnlyList<FightTime> Of(string guid) => ofUnits.TryGetValue(guid, out var fights) ? fights : [];

    /// <summary>What it does then belongs to a fight.</summary>
    public bool Has(string guid, long timeMs) => ofUnits.TryGetValue(guid, out var fights) && fights.Exists(f => f.Has(timeMs));
}
