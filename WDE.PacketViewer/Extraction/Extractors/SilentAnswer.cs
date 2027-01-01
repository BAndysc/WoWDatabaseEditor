using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors.ActionReaction;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>A creature casts something right after a deed of the player, and says nothing.</summary>
/// <param name="Guid">of the creature</param>
/// <param name="FromPacket">the first thing which it does</param>
/// <param name="ToPacket">the last one</param>
/// <param name="Spells">which it casts</param>
internal readonly record struct SilentAnswer(string Guid, int FromPacket, int ToPacket, IReadOnlyList<uint> Spells)
{
    /// <summary>What comes after a longer pause is something else.</summary>
    private const int MaxPause = 3000;
    /// <summary>But when it is gone then, that is the end of it.</summary>
    private const int MaxPauseToDespawn = 8000;
    /// <summary>What it did that long before it does anyway.</summary>
    private const int HabitTime = 120000;

    /// <param name="events">of the sniff, in the order of time</param>
    /// <param name="entry">of the creature</param>
    /// <param name="deed">of the player</param>
    /// <param name="withinMs">the first cast comes that soon</param>
    /// <returns>null = it does nothing, or it speaks as well: that is a scene</returns>
    public static SilentAnswer? Find(IReadOnlyList<SniffEvent> events, uint entry, SceneTrigger deed, int withinMs)
    {
        var start = events.FirstAt(deed.TimeMs);
        var guid = events.Skip(start).TakeWhile(e => e.TimeMs <= deed.TimeMs + withinMs).FirstOrDefault(e => e.Entry == entry && IsCast(e))?.Guid;
        if (guid == null)
            return null;
        var habits = HabitsOf(events, guid, deed.TimeMs);
        SniffEvent? first = null, last = null, credit = null;
        var spells = new List<uint>();
        for (int i = start; i < events.Count && events[i].TimeMs <= (last?.TimeMs + MaxPause ?? deed.TimeMs + withinMs); ++i)
        {
            var e = events[i];
            if (e.Type == SniffEventType.QuestKillCredit && first == null)
                credit ??= e;
            if (e.Guid != guid)
                continue;
            if (e.Type is SniffEventType.Chat or SniffEventType.CombatEnter)
                return null;
            if (!SceneBuilder.IsStep(e) || habits.Contains(ActorHabit.Of(guid, e)))
                continue;
            first ??= e;
            last = e;
            if (IsCast(e) && !spells.Contains(e.Spell!.Value))
                spells.Add(e.Spell.Value);
        }
        return spells.Count == 0 ? null : new SilentAnswer(guid, (credit ?? first)!.Packet, (DespawnAfter(events, guid, last!) ?? last)!.Packet, spells);
    }

    /// <returns>null = it does something else before, or it stays</returns>
    private static SniffEvent? DespawnAfter(IReadOnlyList<SniffEvent> events, string guid, SniffEvent last)
    {
        for (int i = events.FirstAt(last.TimeMs); i < events.Count && events[i].TimeMs <= last.TimeMs + MaxPauseToDespawn; ++i)
            if (events[i] is var e && e.Guid == guid && e.Packet > last.Packet && (e.Type == SniffEventType.Despawn || SceneBuilder.IsStep(e)))
                return e.Type == SniffEventType.Despawn ? e : null;
        return null;
    }

    private static HashSet<ActorHabit<string>> HabitsOf(IReadOnlyList<SniffEvent> events, string guid, long before)
    {
        var habits = new HashSet<ActorHabit<string>>();
        for (int i = events.FirstAt(before - HabitTime); i < events.Count && events[i].TimeMs < before; ++i)
            if (events[i].Guid == guid && SceneBuilder.IsStep(events[i]))
                habits.Add(ActorHabit.Of(guid, events[i]));
        return habits;
    }

    private static bool IsCast(SniffEvent e) => e is { Type: SniffEventType.SpellCast, Spell: > 0, IsOfCreature: true };
}
