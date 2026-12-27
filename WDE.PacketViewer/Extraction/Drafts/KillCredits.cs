using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The credits for a quest which a script gives to the player: nobody died, nothing was used, and no spell gives them.</summary>
public static class KillCredits
{
    /// <summary>What gives a credit comes so shortly before it, or right after it.</summary>
    private const int CauseBeforeMs = 1500, CauseAfterMs = 300;

    /// <summary>The answer of a script comes at once.</summary>
    private const int SpellBeforeMs = 300;

    private const int MaxShownPackets = 5;

    /// <summary>Adds a step for each credit next to a step of the scene. The packet does not tell who gives it: it is the actor
    /// the credit is for, or the one who does something in this moment.</summary>
    /// <param name="steps">of the scene, in their order</param>
    /// <param name="sceneStart">the time of the first step in the sniff</param>
    /// <param name="events">of the sniff</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="spells">of the client</param>
    /// <param name="notes">each credit is explained</param>
    public static void Add(List<SceneStep> steps, long sceneStart, IReadOnlyList<SniffEvent> events, int fromPacket, int toPacket, IDbcSpellService spells, List<string> notes)
    {
        // by the entry whose script gives it, null = not known
        var found = new List<(SniffEvent Credit, uint? Giver)>();
        foreach (var e in events)
        {
            if (e.Type != SniffEventType.QuestKillCredit || e.Packet < fromPacket || e.Packet > toPacket || e.Id is not { } credit || !IsOfScript(e, credit, events, spells))
                continue;
            var time = e.TimeMs - sceneStart;
            if (steps.Where(s => s.Actor != null && time - s.Time is >= -CauseAfterMs and <= CauseBeforeMs).OrderByDescending(s => s.Entry == credit).ThenBy(s => Math.Abs(time - s.Time)).FirstOrDefault() is not { } next)
            {
                found.Add((e, null));
                continue;
            }
            found.Add((e, next.Entry));
            if (Math.Abs(time - next.Time) < SceneBuilder.SameMomentMs)
                time = next.Time;
            var at = steps.FindIndex(s => s.Time > time);
            steps.Insert(at == -1 ? steps.Count : at, new SceneStep { Kind = SceneStepKind.KillCredit, Entry = next.Entry, Actor = next.Actor, AppearedAt = next.AppearedAt, Time = Math.Max(time, 0), Packet = e.Packet, Id = credit, TargetsPlayer = true });
        }
        foreach (var same in found.GroupBy(f => (f.Credit.Id, f.Credit.Quest, f.Giver)))
        {
            var (first, count) = (same.First().Credit, same.Count());
            var packets = string.Join(", ", same.Take(MaxShownPackets).Select(f => f.Credit.Packet)) + (count > MaxShownPackets ? "..." : "");
            notes.Add($"The player gets the credit {first.Id} of the quest {first.Quest} {(count == 1 ? $"at {first.TimeMs - sceneStart} ms (packet {packets})" : $"{count} times (packets {packets})")}, no death and no spell gives it: " +
                      (same.Key.Giver is { } giver ? $"the draft gives it with the script of {giver}" : "no actor does something in this moment, find out what gives it") +
                      (FindSpellOfPlayer(first, events) is { } spell ? $". Right before it the player casts {spells.Named(spell)} (packet {first.Packet} is the credit): rather a script answers to this spell, check it" : ""));
        }
    }

    /// <summary>The last spell of a player before the credit, null = none.</summary>
    private static uint? FindSpellOfPlayer(SniffEvent credit, IReadOnlyList<SniffEvent> events)
    {
        uint? found = null;
        for (int i = SceneTrigger.LowerBound(events, credit.TimeMs - SpellBeforeMs); i < events.Count && events[i].TimeMs <= credit.TimeMs; ++i)
            if (SceneTrigger.IsSpellOfPlayer(events[i]))
                found = events[i].Spell;
        return found;
    }

    private static bool IsOfScript(SniffEvent e, uint credit, IReadOnlyList<SniffEvent> events, IDbcSpellService spells)
    {
        // an object which was used
        if (e.Guid != null && !e.IsOfCreature)
            return false;
        return !events.Any(cause => cause.TimeMs - e.TimeMs is >= -CauseBeforeMs and <= CauseAfterMs && cause.Type switch
        {
            // (not every packet tells who died)
            SniffEventType.Death => e.Guid != null ? cause.Guid == e.Guid : cause.Entry == credit && cause.IsOfCreature,
            SniffEventType.SpellCast or SniffEventType.SpellCastStart => cause.Spell is { } spell && spells.GivesCredit(spell, credit),
            _ => false
        });
    }
}
