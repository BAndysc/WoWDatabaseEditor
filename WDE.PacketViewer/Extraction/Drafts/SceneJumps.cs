using System;
using System.Collections.Generic;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A jump which a spell makes.</summary>
/// <param name="Entry">who jumps</param>
/// <param name="Packet">of the jump</param>
/// <param name="Spell">which throws it</param>
public readonly record struct SpellJump(uint Entry, int Packet, uint Spell);

/// <summary>A creature which a spell throws away, or which charges with one, does not jump on its own.</summary>
public static class SceneJumps
{
    /// <summary>The missile of a spell flies up to so long.</summary>
    private const int MissileMs = 2500;

    /// <param name="steps">of the scene, without the jumps of spells afterwards</param>
    /// <param name="events">of the sniff, in the order of time</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    /// <param name="spells">of the client</param>
    public static IReadOnlyList<SpellJump> RemoveOfSpells(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, long startMs, IDbcSpellService spells)
    {
        var left = new List<SpellJump>();
        steps.RemoveAll(step =>
        {
            if (step is not { Kind: SceneStepKind.Jump, Actor: { } actor } || FindSpell(actor, step.Time + startMs, events, spells) is not { } spell)
                return false;
            left.Add(new SpellJump(step.Entry, step.Packet, spell));
            return true;
        });
        return left;
    }

    private static uint? FindSpell(string actor, long time, IReadOnlyList<SniffEvent> events, IDbcSpellService spells)
    {
        uint? found = null;
        for (int i = SceneTrigger.LowerBound(events, time - MissileMs); i < events.Count && events[i].TimeMs <= time + SceneBuilder.SameMomentMs; ++i)
        {
            if (events[i] is not { Type: SniffEventType.SpellCast, Spell: { } spell } cast)
                continue;
            var isThrown = (cast.Target == actor || cast.Targets?.Contains(actor) == true) && spells.ThrowsTarget(spell);
            if (isThrown || cast.Guid == actor && Math.Abs(cast.TimeMs - time) <= SceneBuilder.SameMomentMs && spells.MovesCaster(spell))
                found = spell;
        }
        return found;
    }
}
