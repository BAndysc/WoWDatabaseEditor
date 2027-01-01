using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>An actor casts a spell which does nothing on its own, and the player casts others then: a script of that spell makes the player do it.</summary>
public static class DummyOrders
{
    /// <summary>The dummy can be a short aura, and what comes of it comes when it ends.</summary>
    private const int AnswerMs = 1500;
    /// <summary>What comes at once is surely of the spell, whoever it hits.</summary>
    private const int AtOnceMs = 50;

    /// <summary>The player casts at once what the spell of an actor should do: the draft does it.</summary>
    /// <param name="steps">of the scene in their order, get the casts</param>
    /// <param name="sceneStart">the time of the first step in the sniff</param>
    /// <param name="events">of the sniff</param>
    /// <param name="spells">of the client</param>
    /// <param name="notes">each cast is explained</param>
    public static void Add(List<SceneStep> steps, long sceneStart, IReadOnlyList<SniffEvent> events, IDbcSpellService spells, List<string> notes)
    {
        var drafted = steps.Where(s => s.Kind == SceneStepKind.PlayerCast).Select(s => s.Id).ToHashSet();
        foreach (var order in steps.Where(s => s.Kind == SceneStepKind.Cast).DistinctBy(s => s.Id).ToList())
        {
            if (!spells.IsOnlyForScripts(order.Id) || !spells.DoesNothingAlone(order.Id))
                continue;
            var answers = FindAnswers(order, sceneStart + order.Time, events, AtOnceMs).Where(spell => spells.Exists(spell) && !drafted.Contains(spell)).ToList();
            // (what another answer triggers comes on its own)
            answers.RemoveAll(spell => answers.Exists(other => spells.TriggeredSpells(other).Contains(spell)));
            if (answers.Count == 0)
                continue;
            drafted.UnionWith(answers);
            // (a scene with several plays of an actor has the spell several times)
            foreach (var cast in steps.Where(s => s.Kind == SceneStepKind.Cast && s.Id == order.Id).ToList())
                steps.InsertRange(steps.IndexOf(cast) + 1, answers.Select(spell => new SceneStep
                {
                    Kind = SceneStepKind.PlayerCast, Entry = cast.Entry, Number = cast.Number, Actor = cast.Actor, AppearedAt = cast.AppearedAt, Id = spell, TargetsPlayer = true, Packet = cast.Packet, Time = cast.Time
                }));
            notes.Add($"The player casts {spells.Named(answers)} in the moment in which {order.Entry} casts {spells.Named(order.Id)}, and never without it: that spell does nothing on its own, on the original server its script " +
                "(spell_script_names) makes the player do it. When yours has none, the draft does it; when it has one, take the cast of the player out of the draft");
        }
    }

    /// <param name="steps">of the scene</param>
    /// <param name="sceneStart">the time of the first step in the sniff</param>
    /// <param name="events">of the sniff</param>
    /// <param name="spells">of the client</param>
    /// <returns>a note for each such spell</returns>
    public static IEnumerable<string> NotesOf(IReadOnlyList<SceneStep> steps, long sceneStart, IReadOnlyList<SniffEvent> events, IDbcSpellService spells)
    {
        var drafted = steps.Where(s => s.Kind == SceneStepKind.PlayerCast).Select(s => s.Id).ToHashSet();
        foreach (var order in steps.Where(s => s is { Kind: SceneStepKind.Cast, TargetsPlayer: true }).DistinctBy(s => s.Id))
            if (spells.DoesNothingAlone(order.Id) && FindAnswers(order, sceneStart + order.Time, events, AnswerMs) is { Count: > 0 } answers && !answers.Exists(drafted.Contains))
                yield return DraftQuestion.Of($"{spells.Named(order.Id)} of {order.Entry} does nothing on its own. The player casts {spells.Named(answers)} right after it: on the original server a script of that spell " +
                    "(spell_script_names) makes the player do it. When yours has none, let the script make the player cast them instead, unless another event does it already");
    }

    /// <returns>what the player casts after the spell, and never without it</returns>
    private static List<uint> FindAnswers(SceneStep cast, long time, IReadOnlyList<SniffEvent> events, int withinMs)
    {
        var (found, order) = (new List<uint>(), cast.Id);
        for (int i = events.FirstAt(time); i < events.Count && events[i].TimeMs <= time + withinMs; ++i)
            if (SceneTrigger.IsSpellOfOwnPlayer(events[i]) && events[i].Spell is { } spell && spell != order && !found.Contains(spell))
                found.Add(spell);
        if (found.Count == 0)
            return found;
        long? lastOrder = null;
        foreach (var e in events)
            if (e.Type == SniffEventType.SpellCast && e.Spell == order)
                lastOrder = e.TimeMs;
            else if (e.Spell is { } spell && (e.Type == SniffEventType.PlayerUseItem || SceneTrigger.IsSpellOfOwnPlayer(e) && !(e.TimeMs - lastOrder <= withinMs)))
                found.Remove(spell);
            // (what hits the caster can be what starts it: it would never end)
            else if (e is { Type: SniffEventType.SpellCast, Spell: { } hit } && cast.Actor is { } caster && e.IsOn(caster))
                found.Remove(hit);
        return found;
    }
}
