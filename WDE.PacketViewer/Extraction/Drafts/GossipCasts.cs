using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The player selects an option of a gossip, or clicks a creature, and casts spells in the same moment: nobody is that quick, the script of the creature does it.</summary>
public static class GossipCasts
{
    /// <summary>From the option to the casts.</summary>
    private const int AnswerMs = 500;

    /// <param name="steps">of the scene in their order, get the casts</param>
    /// <param name="sceneStart">the time of the first step in the sniff</param>
    /// <param name="trigger">what starts the scene</param>
    /// <param name="events">of the sniff</param>
    /// <param name="spells">of the client</param>
    /// <param name="notes">the casts are explained</param>
    /// <param name="ofClick">what the server casts on its own when the player clicks the creature</param>
    public static void Add(List<SceneStep> steps, long sceneStart, SceneTrigger trigger, IReadOnlyList<SniffEvent> events, IDbcSpellService spells, List<string> notes, IReadOnlyList<uint>? ofClick = null)
    {
        var isClick = trigger.Kind == SceneTriggerKind.SpellClick;
        if (!isClick && trigger.Kind != SceneTriggerKind.GossipSelect || trigger.IsGameObject || steps.Find(s => s.Entry == trigger.Entry && s.Actor != null) is not { } speaker)
            return;
        var (casts, explained) = (new List<SniffEvent>(), new HashSet<uint>());
        foreach (var spell in ofClick ?? [])
            explained.UnionWith(spells.TriggeredSpells(spell).Prepend(spell));
        for (int i = events.FirstAt(trigger.TimeMs); i < events.Count && events[i].TimeMs <= trigger.TimeMs + AnswerMs; ++i)
        {
            if (events[i] is not { Type: SniffEventType.SpellCast, Spell: { } spell } cast)
                continue;
            if (SceneTrigger.IsSpellOfOwnPlayer(cast))
            {
                // (the click has a spell of its own, and getting on a vehicle as well)
                if (isClick && (explained.Count == 0 || spells.IsBoarding(spell)))
                    explained.Add(spell);
                if (spells.Exists(spell) && !explained.Contains(spell) && !casts.Exists(c => c.Spell == spell))
                    casts.Add(cast);
            }
            // (a spell of a creature on the player can make it cast: other notes tell about that)
            else if (cast.IsOfCreature && cast.Guid == speaker.Actor)
                return;
            explained.UnionWith(spells.TriggeredSpells(spell));
        }
        casts.RemoveAll(c => explained.Contains(c.Spell!.Value) || steps.Exists(s => s.Kind == SceneStepKind.PlayerCast && s.Id == c.Spell));
        if (casts.Count == 0)
            return;
        steps.InsertRange(0, casts.Select(cast => new SceneStep
        {
            Kind = SceneStepKind.PlayerCast, Entry = speaker.Entry, Number = speaker.Number, Actor = speaker.Actor, AppearedAt = speaker.AppearedAt, Id = cast.Spell!.Value, TargetsPlayer = true,
            Packet = cast.Packet, Time = Math.Min(Math.Max(cast.TimeMs - sceneStart, 0), steps[0].Time)
        }));
        // (the last one before those which do something)
        var idle = casts.Skip(1).Zip(casts, (next, cast) => spells.IsOnlyForScripts(cast.Spell!.Value) && !spells.IsOnlyForScripts(next.Spell!.Value)).ToList().IndexOf(true);
        var orders = idle != -1 ? $". {spells.Named(casts[idle].Spell!.Value)} does nothing on its own: when the database has a script for it (spell_script_names) which casts the ones after it, take these out of the draft" : "";
        notes.Add($"The player casts {spells.Named(casts.Select(c => c.Spell!.Value).ToList())} right after {(isClick ? "the click" : "the option is selected")} (packets {casts[0].Packet} - {casts[^1].Packet}): the draft makes the player do it{orders}");
    }
}
