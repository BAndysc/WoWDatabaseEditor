using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A change of what the creature is, which each of them made the same time after its spawn: a script waits.</summary>
/// <param name="What">e.g. its stand state, for a note</param>
/// <param name="After">from the spawn on</param>
/// <param name="Count">of the creatures</param>
/// <param name="FirstPacket">of the first one</param>
public readonly record struct TimedState(string What, TimeRange After, int Count, int FirstPacket);

/// <summary>What changes in creatures before anybody fights them.</summary>
public sealed class TimedStates
{
    private const int EnoughCreatures = 3;
    /// <summary>Sooner it is a part of the spawn.</summary>
    private const int OfSpawnMs = 700;
    /// <summary>The server looks at its timers only from time to time.</summary>
    private const int UsualSpreadMs = 2000;

    private readonly record struct Change(SniffEventType Type, uint From, uint To);
    private readonly record struct Seen(string Guid, int AfterMs, int Packet);

    private readonly Dictionary<Change, List<Seen>> changes = [];

    internal static bool IsState(SniffEventType type) =>
        type is SniffEventType.StandState or SniffEventType.EmoteState or SniffEventType.NpcFlagsChanged or SniffEventType.UnitFlagsChanged;

    /// <param name="e">see <see cref="IsState"/></param>
    /// <param name="afterSpawnMs">since the spawn of the creature</param>
    internal void Add(SniffEvent e, long afterSpawnMs)
    {
        if (afterSpawnMs < OfSpawnMs)
            return;
        var change = new Change(e.Type, (uint)(e.OldValue ?? 0), e.Id ?? 0);
        if (!changes.TryGetValue(change, out var seen))
            seen = changes[change] = [];
        seen.Add(new Seen(e.Guid!, (int)afterSpawnMs, e.Packet));
    }

    /// <summary>In the order of their times.</summary>
    public IEnumerable<TimedState> Find() => changes.Where(c => IsTimed(c.Value))
        .Select(c => new TimedState(Describe(c.Key), TimeRange.Of([.. c.Value.Select(s => s.AfterMs)])!.Value, c.Value.Count, c.Value[0].Packet)).OrderBy(s => s.After.Min);

    // (who does it several times has another reason)
    private static bool IsTimed(List<Seen> seen) => seen.Count >= EnoughCreatures && seen.Max(s => s.AfterMs) - seen.Min(s => s.AfterMs) <= UsualSpreadMs &&
        seen.DistinctBy(s => s.Guid).Count() == seen.Count;

    private static string Describe(Change change) => change.Type switch
    {
        SniffEventType.StandState => $"its stand state from {change.From} to {change.To}",
        SniffEventType.EmoteState => $"its emote state from {change.From} to {change.To}",
        SniffEventType.NpcFlagsChanged => $"its npc flags from {(GameDefines.NpcFlags)change.From} to {(GameDefines.NpcFlags)change.To}",
        _ => $"its unit flags from {(GameDefines.UnitFlags)change.From} to {(GameDefines.UnitFlags)change.To}"
    };
}
