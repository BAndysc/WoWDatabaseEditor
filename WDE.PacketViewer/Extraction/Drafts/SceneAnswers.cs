using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A spell of the player hits an actor, and the actor does something at once.</summary>
/// <param name="Spell">of the player, or of the vehicle which they drive</param>
/// <param name="Time">of the hit, from the start of the scene</param>
/// <param name="IsRepeated">the spell hits the actor several times in the scene: it is no part of what the actor does one after another</param>
/// <param name="IsKnown">an earlier hit had the same answer</param>
/// <param name="IsByVehicle">the player drives the one who casts it</param>
public readonly record struct SceneHit(uint Spell, long Time, bool IsRepeated = false, bool IsKnown = false, bool IsByVehicle = false);

/// <summary>Finds the steps for which the actor waits until a spell of the player hits it: the player does it at another time in each play.</summary>
public static class SceneAnswers
{
    /// <summary>The server answers with its next update.</summary>
    private const int AnswerMs = 300;
    private const int WithStartMs = 500;
    /// <summary>In percent of the hits: fewer answers are chance.</summary>
    private const int UsualAnswer = 75;

    /// <param name="hit">for which the actor waits</param>
    /// <param name="entry">of the actor</param>
    /// <param name="waits">false = the draft can't do it</param>
    public static string Describe(SceneHit hit, uint entry, bool waits) => waits
        ? $"The spell {hit.Spell} of the player hits {entry} at {hit.Time} ms: the draft answers the hit, it doesn't wait for a fixed time"
        : DraftQuestion.Of($"The spell {hit.Spell} of the player hits {entry} at {hit.Time} ms: the draft goes on at a fixed time. Start what comes after it from the event of the hit");

    /// <param name="steps">of one actor</param>
    /// <returns>questions about spells which hit it several times, with another answer each time</returns>
    public static IEnumerable<string> QuestionsOfRepeated(IEnumerable<SceneStep> steps)
    {
        foreach (var ofSpell in steps.Where(s => s.Hit is { IsRepeated: true, IsKnown: false }).GroupBy(s => (s.Entry, s.Hit!.Value.Spell)))
            if (ofSpell.Select(s => s.Hit!.Value.Time).Distinct().ToList() is { Count: > 1 } times)
                yield return DraftQuestion.Of($"The spell {ofSpell.Key.Spell} hits {ofSpell.Key.Entry} several times and the answer changes (at {string.Join(", ", times)} ms): the draft has one event with all answers, " +
                    "which does all of them at each hit. Let phases, or conditions, choose the one of the moment");
    }

    /// <summary>Tells the steps which come right after a hit about it.</summary>
    /// <param name="steps">of the scene, in their order</param>
    /// <param name="events">of the sniff</param>
    /// <param name="sceneStart">the time of the first step in the sniff</param>
    /// <param name="actors">the guids</param>
    /// <param name="objects">all of the sniff by the guid</param>
    public static void Mark(IReadOnlyList<SceneStep> steps, IReadOnlyList<SniffEvent> events, long sceneStart, IReadOnlyCollection<string> actors, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        if (steps.Count == 0)
            return;
        var fights = new FightTimes(events, objects.Values);
        var end = sceneStart + steps.Max(s => s.Time);
        foreach (var actor in actors)
        {
            var own = steps.Where(s => s.Actor == actor && s.Kind != SceneStepKind.Turn).ToList();
            if (own.Count == 0)
                continue;
            var known = new HashSet<(uint Spell, SceneStepKind Kind, uint Id, string? Text)>();
            // (what comes with the start is the answer to the trigger of the scene)
            var hits = new List<SniffEvent>();
            for (int i = events.FirstAt(sceneStart + WithStartMs + 1); i < events.Count && events[i].TimeMs <= end; ++i)
                if (events[i].IsOn(actor) && IsOfPlayer(events, i) && !fights.Has(actor, events[i].TimeMs))
                    hits.Add(events[i]);
            foreach (var hit in hits)
            {
                var spell = hit.Spell!.Value;
                var isRepeated = hits.Exists(other => other != hit && other.Spell == spell);
                foreach (var step in own.Where(s => s.Hit == null && s.Time + sceneStart - hit.TimeMs is >= 0 and <= AnswerMs))
                    if (IsUsual(step, spell, events, objects, fights))
                        step.Hit = new SceneHit(spell, hit.TimeMs - sceneStart, isRepeated, !known.Add((spell, step.Kind, step.Id, step.Text)), hit.ObjectType != UniversalHighGuid.Player);
            }
        }
    }

    /// <summary>The player casts it, on their own or with the vehicle, or a spell of theirs triggers it.</summary>
    private static bool IsOfPlayer(IReadOnlyList<SniffEvent> events, int index)
    {
        if (events[index] is not { Type: SniffEventType.SpellCast, Spell: > 0 } e)
            return false;
        if (e.ObjectType == UniversalHighGuid.Player || e.ByPlayer == true)
            return true;
        if (e is not { WhileControlled: true, TriggeredBy: { } parent })
            return false;
        for (int i = index - 1; i >= 0 && e.TimeMs - events[i].TimeMs <= TriggersMs; --i)
            if (events[i].Guid == e.Guid && events[i].Spell == parent)
                return events[i].ByPlayer == true;
        return false;
    }

    /// <summary>A missile hits so long after the cast, at most.</summary>
    private const int TriggersMs = 20_000;

    /// <summary>All creatures of the entry do it, each time when the spell hits them.</summary>
    private static bool IsUsual(SceneStep step, uint spell, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects, FightTimes fights)
    {
        var (all, answered) = (0, 0);
        for (int i = 0; i < events.Count; ++i)
        {
            if (events[i].Spell != spell || !IsOfPlayer(events, i) || HitOf(events[i], step, objects) is not { } creature || fights.Has(creature, events[i].TimeMs))
                continue;
            ++all;
            for (int j = i + 1; j < events.Count && events[j].TimeMs - events[i].TimeMs <= AnswerMs; ++j)
                if (events[j].Guid == creature && SceneBuilder.KindOf(events[j]) == step.Kind && (step.Kind != SceneStepKind.Cast || events[j].Spell == step.Id))
                {
                    ++answered;
                    break;
                }
        }
        return Amounts.IsAtLeast(answered, all, UsualAnswer);
    }

    /// <returns>the creature of the entry which was hit, null = none was</returns>
    private static string? HitOf(SniffEvent hit, SceneStep step, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        foreach (var target in hit.Targets ?? (hit.Target is { } only ? [only] : []))
            if (objects.GetValueOrDefault(target)?.Entry == step.Entry)
                return target;
        return null;
    }
}
