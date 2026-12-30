using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>At the end of its work the creature gives itself an aura, e.g. it falls asleep, and when that one ends it begins to work again on its own.</summary>
/// <param name="Spell">of the aura</param>
/// <param name="LastsMs">the aura, when nobody takes it off</param>
/// <param name="GoesAfterMs">from the end of the aura to the first step</param>
/// <param name="Times">it was seen so many times</param>
public sealed record SceneRest(uint Spell, int LastsMs, int GoesAfterMs, int Times)
{
    private const int Fewest = 3;
    /// <summary>In percent of the ends which nobody else caused.</summary>
    private const int MostOfThem = 80;
    /// <summary>What comes later has another reason.</summary>
    private const int LatestMs = 3000;

    /// <summary>Until then the pause between two rounds lasts.</summary>
    public int PauseMs => LastsMs + (int)TimeRounding.Pause(GoesAfterMs);

    /// <param name="sniff">with all creatures of the entry</param>
    /// <param name="entry">which goes from thing to thing</param>
    /// <param name="spell">which it casts on itself at its own place</param>
    /// <param name="spells">of the client</param>
    /// <returns>null = nothing begins when the aura ends</returns>
    public static SceneRest? Find(SniffEventCollector sniff, uint entry, uint spell, IDbcSpellService spells)
    {
        if (sniff.Visits.Of(entry) is not { AreItsWay: true } visits || !spells.HasEnd(spell))
            return null;
        List<int> pauses = [];
        var ends = 0;
        for (int i = 0; i < sniff.Events.Count; ++i)
        {
            if (sniff.Events[i] is not { Type: SniffEventType.AuraRemoved, Guid: { } guid } end || end.Entry != entry || end.Spell != spell || IsWoken(sniff.Events, i))
                continue;
            for (int j = i + 1; j < sniff.Events.Count && sniff.Events[j].TimeMs <= end.TimeMs + LatestMs; ++j)
                if (sniff.Events[j] is { Type: SniffEventType.Move } move && move.Guid == guid)
                {
                    if (visits.Of(move.Packet) != null)
                        pauses.Add((int)(move.TimeMs - end.TimeMs));
                    break;
                }
            ends++;
        }
        return pauses.Count >= Fewest && Amounts.IsAtLeast(pauses.Count, ends, MostOfThem)
            ? new SceneRest(spell, (int)spells.GetSpellDuration(spell)!.Value.TotalMilliseconds, CombatTimes.Median(pauses), pauses.Count) : null;
    }

    private static bool IsWoken(IReadOnlyList<SniffEvent> events, int removed)
    {
        var end = events[removed];
        for (int i = events.FirstAt(end.TimeMs - SceneBuilder.SameMomentMs); i < events.Count && events[i].TimeMs <= end.TimeMs; ++i)
            if (events[i].Type == SniffEventType.SpellCast && events[i].Guid != end.Guid && events[i].IsOn(end.Guid!) || events[i].Guid == end.Guid && events[i].Type is SniffEventType.CombatEnter or SniffEventType.Death)
                return true;
        return false;
    }
}
