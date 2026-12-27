using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>One thing which the creatures of an entry do outside of combat: a spell, or the emotes, which share one timer.</summary>
public sealed class AmbientObservation
{
    public List<int> Intervals { get; } = new();
    public Dictionary<uint, int> Emotes { get; } = new();
    public Dictionary<uint, int> TargetEntries { get; } = new();
    public HashSet<string> Units { get; } = new();
    public List<int> Packets { get; } = new();
    public int Count { get; set; }
    public int OnSelf { get; set; }

    /// <summary>null = itself</summary>
    public uint? MostFrequentTarget => TargetEntries.Count > 0 && TargetEntries.Values.Sum() > OnSelf ? TargetEntries.MaxBy(t => t.Value).Key : null;
}

/// <summary>What the creatures of one entry do outside of combat.</summary>
public sealed class AmbientRecord
{
    /// <summary>Instead of a spell: the emotes.</summary>
    public const uint Emotes = 0;

    public required uint Entry { get; init; }
    /// <summary>By the spell, or <see cref="Emotes"/>.</summary>
    public Dictionary<uint, AmbientObservation> Actions { get; } = new();
    /// <summary>How long each creature was seen outside of combat, in milliseconds.</summary>
    public List<long> SeenFor { get; } = new();
}

/// <summary>Finds what creatures do outside of combat. What they do when the player talks to them is left out.</summary>
public sealed class AmbientObserver
{
    /// <summary>The same thing sooner is the same action: a spell on many targets.</summary>
    public const int MinInterval = 500;
    /// <summary>What a creature does right after the player spoke with it is an answer.</summary>
    private const int AnswerTime = 5000;

    private readonly IDbcSpellService spells;

    public AmbientObserver(IDbcSpellService spells)
    {
        this.spells = spells;
    }

    private sealed class Unit
    {
        public required AmbientRecord Record { get; init; }
        /// <summary>null = it fights</summary>
        public long? PeaceSince;
        public long LastSeen;
        public long AnswersUntil;
        public Dictionary<uint, long> Last { get; } = new();
    }

    public IReadOnlyList<AmbientRecord> Observe(IReadOnlyList<SniffEventCollector> sniffs, uint? onlyEntry)
    {
        var records = new Dictionary<uint, AmbientRecord>();
        foreach (var sniff in sniffs)
            Observe(sniff, onlyEntry, records);
        return records.Values.ToList();
    }

    private void Observe(SniffEventCollector sniff, uint? onlyEntry, Dictionary<uint, AmbientRecord> records)
    {
        var entryOf = sniff.Objects.GroupBy(o => o.Value.Guid).ToDictionary(o => o.Key, o => o.First().Key.Entry);
        var units = new Dictionary<string, Unit>();
        foreach (var e in sniff.Events)
        {
            if (e.Guid == null || e.Entry is not { } entry || !e.IsOfCreature || onlyEntry.HasValue && entry != onlyEntry)
                continue;
            if (!records.TryGetValue(entry, out var record))
                record = records[entry] = new AmbientRecord { Entry = entry };
            if (!units.TryGetValue(e.Guid, out var unit))
                unit = units[e.Guid] = new Unit { Record = record, PeaceSince = e.InCombat == true ? null : e.TimeMs };
            unit.LastSeen = e.TimeMs;
            var inPeace = unit.PeaceSince.HasValue && e.InCombat != true;
            switch (e.Type)
            {
                case SniffEventType.CombatEnter:
                    EndPeace(unit);
                    unit.PeaceSince = null;
                    unit.Last.Clear();
                    break;
                case SniffEventType.CombatExit:
                    unit.PeaceSince = e.TimeMs;
                    break;
                case SniffEventType.Death or SniffEventType.Despawn or SniffEventType.OutOfRange:
                    EndPeace(unit);
                    units.Remove(e.Guid);
                    break;
                case SniffEventType.Emote when e.Emote is > 0 and var emote && inPeace && e.TimeMs >= unit.AnswersUntil:
                {
                    if (Add(record, unit, e, AmbientRecord.Emotes) is { } seen)
                        seen.Emotes[(uint)emote] = seen.Emotes.GetValueOrDefault((uint)emote) + 1;
                    break;
                }
                case SniffEventType.SpellCast when e.Spell is { } spell and not CombatObserver.SpellDazed && inPeace && e.Triggered != true && e.ByPlayer != true && !spells.IsNoCombatSpell(spell):
                {
                    if (Add(record, unit, e, spell) is not { } seen)
                        break;
                    var target = e.Target ?? (e.Targets is { Count: 1 } targets ? targets[0] : null);
                    if (target == null || target == e.Guid)
                        seen.OnSelf++;
                    else if (entryOf.TryGetValue(target, out var targetEntry) && targetEntry != 0)
                        seen.TargetEntries[targetEntry] = seen.TargetEntries.GetValueOrDefault(targetEntry) + 1;
                    break;
                }
                default:
                    if (e.Type.IsQuest() || e.Type.IsGossip())
                        unit.AnswersUntil = e.TimeMs + AnswerTime;
                    break;
            }
        }
        foreach (var unit in units.Values)
            EndPeace(unit);
    }

    private static void EndPeace(Unit unit)
    {
        if (unit.PeaceSince is { } since && unit.LastSeen > since)
            unit.Record.SeenFor.Add(unit.LastSeen - since);
    }

    private static AmbientObservation? Add(AmbientRecord record, Unit unit, SniffEvent e, uint spell)
    {
        bool again = unit.Last.TryGetValue(spell, out var before);
        if (again && e.TimeMs - before < MinInterval)
            return null;
        unit.Last[spell] = e.TimeMs;
        if (!record.Actions.TryGetValue(spell, out var seen))
            seen = record.Actions[spell] = new AmbientObservation();
        if (again)
            seen.Intervals.Add((int)(e.TimeMs - before));
        seen.Count++;
        seen.Units.Add(e.Guid!);
        seen.Packets.Add(e.Packet);
        return seen;
    }
}
