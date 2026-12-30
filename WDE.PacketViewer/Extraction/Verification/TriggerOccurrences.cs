using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>The trigger of a script happened.</summary>
/// <param name="Actor">the creature with the script, null = the sniff does not tell which one</param>
/// <param name="TimeMs">in the time of the sniff</param>
/// <param name="Place">of the used object, null = there is none, or it is not known</param>
public readonly record struct TriggerOccurrence(string? Actor, long TimeMs, ScenePosition? Place = null);

public static class TriggerOccurrences
{
    /// <summary>A fight begins with several packets.</summary>
    private const int SameStartMs = 1000;

    /// <summary>All times when the trigger happened to a creature of the entry.</summary>
    /// <param name="trigger">of the script</param>
    /// <param name="events">of the sniff, in the order of time</param>
    /// <param name="entry">the creature with the script</param>
    /// <param name="objects">of the sniff by the guid</param>
    public static List<TriggerOccurrence> Find(ScriptedTrigger trigger, IReadOnlyList<SniffEvent> events, uint entry, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        var found = new List<TriggerOccurrence>();
        var lastOf = new Dictionary<string, long>();
        var startedAt = new Dictionary<string, long>();
        foreach (var e in events)
        {
            // (the core forgets then what it did only once)
            if (trigger.IsOnce && e is { Type: SniffEventType.CombatExit or SniffEventType.Death, Guid: { } over })
                startedAt.Remove(over);
            if (IsOfTarget(trigger.Kind))
            {
                foreach (var target in TargetsOf(e))
                    if (TriggerCheck.IsHit(trigger, e, target) && objects.GetValueOrDefault(target)?.Entry == entry)
                        Add(target, e.TimeMs);
            }
            else if (e.Guid is { } guid && e.Entry == entry)
            {
                if (TriggerCheck.IsHit(trigger, e, guid) || IsSame(trigger, e))
                    Add(guid, e.TimeMs);
            }
            // the packet of a quest has no quest giver, a used object is not the creature
            else if (trigger.Kind is SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward or SceneTriggerKind.UseGameObject or SceneTriggerKind.AreaTrigger && IsSame(trigger, e))
                found.Add(new TriggerOccurrence(null, e.TimeMs, ScenePosition.Of(e.Position ?? (e.Guid is { } used ? objects.GetValueOrDefault(used)?.FirstPosition : null))));
        }
        // not every summon tells that it is one
        if (trigger.OnlySummons && found.Exists(IsSummon))
            found.RemoveAll(o => !IsSummon(o));
        return found;

        void Add(string actor, long time)
        {
            var isNew = !lastOf.TryGetValue(actor, out var last) || time - last > SameStartMs;
            if (isNew && (!startedAt.TryGetValue(actor, out var started) || time - started >= trigger.RestMs))
            {
                found.Add(new TriggerOccurrence(actor, time));
                startedAt[actor] = time;
            }
            lastOf[actor] = time;
        }

        bool IsSummon(TriggerOccurrence occurrence) => occurrence.Actor is { } actor && objects.GetValueOrDefault(actor)?.IsSummon == true;
    }

    private static bool IsSame(ScriptedTrigger trigger, SniffEvent e) => SceneTrigger.Of(e) is { } seen && TriggerCheck.IsSame(trigger, seen);

    private static bool IsOfTarget(SceneTriggerKind kind) => kind == SceneTriggerKind.UseItem;

    private static IEnumerable<string> TargetsOf(SniffEvent e) => e.Type != SniffEventType.SpellCast ? [] : e.Target is { } target ? (e.Targets ?? []).Append(target).Distinct() : e.Targets ?? [];
}
