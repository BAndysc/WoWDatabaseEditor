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
        foreach (var e in events)
        {
            if (e.Type != SniffEventType.QuestKillCredit || e.Packet < fromPacket || e.Packet > toPacket || e.Id is not { } credit || !IsOfScript(e, credit, events, spells))
                continue;
            var time = e.TimeMs - sceneStart;
            var what = $"The player gets the credit {credit} of the quest {e.Quest} at {time} ms (packet {e.Packet}), no death and no spell gives it";
            if (steps.Where(s => s.Actor != null && time - s.Time is >= -CauseAfterMs and <= CauseBeforeMs).OrderByDescending(s => s.Entry == credit).ThenBy(s => Math.Abs(time - s.Time)).FirstOrDefault() is not { } next)
            {
                notes.Add($"{what}: no actor does something in this moment, find out what gives it");
                continue;
            }
            notes.Add($"{what}: the draft gives it with the script of {next.Entry}");
            if (Math.Abs(time - next.Time) < SceneBuilder.SameMomentMs)
                time = next.Time;
            var at = steps.FindIndex(s => s.Time > time);
            steps.Insert(at == -1 ? steps.Count : at, new SceneStep { Kind = SceneStepKind.KillCredit, Entry = next.Entry, Actor = next.Actor, Time = Math.Max(time, 0), Packet = e.Packet, Id = credit, TargetsPlayer = true });
        }
    }

    private static bool IsOfScript(SniffEvent e, uint credit, IReadOnlyList<SniffEvent> events, IDbcSpellService spells)
    {
        // an object which was used
        if (e.Guid != null && !e.IsOfCreature)
            return false;
        return !events.Any(cause => cause.TimeMs - e.TimeMs is >= -CauseBeforeMs and <= CauseAfterMs && cause.Type switch
        {
            SniffEventType.Death => e.Guid != null && cause.Guid == e.Guid,
            SniffEventType.SpellCast or SniffEventType.SpellCastStart => cause.Spell is { } spell && spells.GivesCredit(spell, credit),
            _ => false
        });
    }
}
