using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>An actor casts a spell on the player which does nothing on its own, and the player casts others then: a script of that spell makes the player do it.</summary>
public static class DummyOrders
{
    /// <summary>The dummy can be a short aura, and what comes of it comes when it ends.</summary>
    private const int AnswerMs = 1500;

    /// <param name="steps">of the scene</param>
    /// <param name="sceneStart">the time of the first step in the sniff</param>
    /// <param name="events">of the sniff</param>
    /// <param name="spells">of the client</param>
    /// <returns>a note for each such spell</returns>
    public static IEnumerable<string> NotesOf(IReadOnlyList<SceneStep> steps, long sceneStart, IReadOnlyList<SniffEvent> events, IDbcSpellService spells)
    {
        var drafted = steps.Where(s => s.Kind == SceneStepKind.PlayerCast).Select(s => s.Id).ToHashSet();
        foreach (var order in steps.Where(s => s is { Kind: SceneStepKind.Cast, TargetsPlayer: true }).DistinctBy(s => s.Id))
            if (spells.DoesNothingAlone(order.Id) && FindAnswers(order.Id, sceneStart + order.Time, events) is { Count: > 0 } answers && !answers.Exists(drafted.Contains))
                yield return DraftQuestion.Of($"{spells.Named(order.Id)} of {order.Entry} does nothing on its own. The player casts {spells.Named(answers)} right after it: on the original server a script of that spell " +
                    "(spell_script_names) makes the player do it. When yours has none, let the script make the player cast them instead, unless another event does it already");
    }

    /// <returns>what the player casts after the spell, and never without it</returns>
    private static List<uint> FindAnswers(uint order, long time, IReadOnlyList<SniffEvent> events)
    {
        var found = new List<uint>();
        for (int i = events.FirstAt(time); i < events.Count && events[i].TimeMs <= time + AnswerMs; ++i)
            if (SceneTrigger.IsSpellOfOwnPlayer(events[i]) && events[i].Spell is { } spell && spell != order && !found.Contains(spell))
                found.Add(spell);
        if (found.Count == 0)
            return found;
        long? lastOrder = null;
        foreach (var e in events)
            if (e.Type == SniffEventType.SpellCast && e.Spell == order)
                lastOrder = e.TimeMs;
            else if (e.Spell is { } spell && (e.Type == SniffEventType.PlayerUseItem || SceneTrigger.IsSpellOfOwnPlayer(e) && !(e.TimeMs - lastOrder <= AnswerMs)))
                found.Remove(spell);
        return found;
    }
}
