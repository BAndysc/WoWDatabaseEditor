using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

public enum AmbientKind
{
    Spell,
    /// <summary>All emotes: they share one timer.</summary>
    Emotes,
    /// <summary>All lines, a random one is said.</summary>
    Lines
}

/// <summary>What is repeated. Only a spell has an id.</summary>
public readonly record struct AmbientKey(AmbientKind Kind, uint Spell = 0)
{
    public static readonly AmbientKey Emotes = new(AmbientKind.Emotes), Lines = new(AmbientKind.Lines);
    public static AmbientKey Of(uint spell) => new(AmbientKind.Spell, spell);
}

/// <summary>One thing which the creatures of an entry do outside of combat.</summary>
public sealed class AmbientObservation
{
    /// <summary>The next line is always the same one: a monologue. A random one follows sometimes.</summary>
    private const float SameNext = 0.8f;
    private const int FewLines = 3;

    private readonly Dictionary<(string line, string next), int> followedBy = new();

    /// <summary>The first event of each line, and how many times it was said.</summary>
    public Dictionary<string, (SniffEvent First, int Count)> Lines { get; } = new();
    /// <summary>How many lines were said while others spoke next to it.</summary>
    public int InTalk { get; set; }

    /// <summary>The lines belong to a scene: others answer, or they come in the same order.</summary>
    public bool IsScene => InTalk * 2 > Count || Lines.Count >= FewLines && IsMonologue || Lines.Values.All(l => l.Count == 1);

    private bool IsMonologue => followedBy.Count > 0 && followedBy.GroupBy(f => f.Key.line).Sum(g => g.Max(f => f.Value)) >= followedBy.Values.Sum() * SameNext;

    public void AddLine(SniffEvent e, string? before)
    {
        Lines[e.Text!] = Lines.TryGetValue(e.Text!, out var said) ? (said.First, said.Count + 1) : (e, 1);
        if (before != null)
            followedBy[(before, e.Text!)] = followedBy.GetValueOrDefault((before, e.Text!)) + 1;
    }

    public List<int> Intervals { get; } = new();
    public Dictionary<uint, int> Emotes { get; } = new();
    public Dictionary<uint, int> TargetEntries { get; } = new();
    public HashSet<string> Units { get; } = new();
    public List<int> Packets { get; } = new();
    public int Count { get; set; }
    public int OnSelf { get; set; }

    /// <summary>The longest pause of a timer is so many times its shortest one, not more.</summary>
    public const int MaxSpread = 10;
    /// <summary>Gestures of a talk, a dance of many steps, reactions: no timer makes such pauses.</summary>
    public bool IsIrregular => Intervals.Count > 0 && Intervals.Max() > Intervals.Min() * MaxSpread;

    /// <summary>With fewer creatures it can be a part of a scene.</summary>
    private const int BuffedUnits = 3;
    /// <summary>Each of them casts a long buff on itself, and not again before it is over.</summary>
    public bool IsOwnBuff(int durationMs) => Units.Count >= BuffedUnits && OnSelf == Count && Intervals.All(pause => pause >= durationMs / 2);

    /// <summary>null = itself</summary>
    public uint? MostFrequentTarget => TargetEntries.Count > 0 && TargetEntries.Values.Sum() > OnSelf ? TargetEntries.MaxBy(t => t.Value).Key : null;
}

/// <summary>How many of the creatures of an entry do something.</summary>
public enum AmbientShare
{
    Most,
    /// <summary>Less than a half.</summary>
    Some,
    /// <summary>Less than a quarter: it belongs to some spawns, or to something near them.</summary>
    Few
}

/// <summary>A spell which always comes the same time after another one: one script does both.</summary>
/// <param name="First">the spell before it</param>
/// <param name="DelayMs">from that one, in the middle of what was seen</param>
/// <param name="Times">it was seen so many times</param>
public readonly record struct AmbientFollow(uint First, int DelayMs, int Times);

/// <summary>What the creatures of one entry do outside of combat.</summary>
public sealed class AmbientRecord
{
    public required uint Entry { get; init; }
    public Dictionary<AmbientKey, AmbientObservation> Actions { get; } = new();
    /// <summary>The emotes which came with a line. Far from the player only the emote is seen, not the line.</summary>
    public HashSet<uint> EmotesOfLines { get; } = new();
    /// <summary>With fewer creatures it can be a chance that the others didn't do it.</summary>
    private const int FewUnits = 4;

    /// <summary>The longest time of each creature in sight without a break, outside of combat, in milliseconds.</summary>
    public Dictionary<string, long> LongestSight { get; } = new();

    /// <summary>The creatures which did it, or had the time to do it.</summary>
    public int UnitsWithTimeFor(AmbientObservation seen)
    {
        var longest = seen.Intervals.Count == 0 ? 0 : seen.Intervals.Max();
        return seen.Units.Count + LongestSight.Count(unit => unit.Value > longest && !seen.Units.Contains(unit.Key));
    }

    public AmbientShare ShareOf(AmbientObservation seen) => UnitsWithTimeFor(seen) switch
    {
        < FewUnits => AmbientShare.Most,
        var units when seen.Units.Count * 4 < units => AmbientShare.Few,
        var units when seen.Units.Count * 2 < units => AmbientShare.Some,
        _ => AmbientShare.Most
    };

    /// <summary>A script of the entry can have it: a spell which only some do changes how they look, the others must not get it.</summary>
    public bool IsOfEntry(AmbientKey key, AmbientObservation seen) => ShareOf(seen) switch
    {
        AmbientShare.Most => true,
        AmbientShare.Some => key.Kind != AmbientKind.Spell,
        _ => false
    };

    /// <summary>The pauses from the last cast of a spell to the next one of another.</summary>
    internal Dictionary<(uint First, uint Then), List<int>> Pauses { get; } = new();

    /// <summary>The spells which follow another one, by the spell.</summary>
    public IReadOnlyDictionary<uint, AmbientFollow> Follows => follows ??= FindFollows();
    private Dictionary<uint, AmbientFollow>? follows;

    private const int MinFollows = 3;
    /// <summary>In milliseconds: a timer of the server is that exact.</summary>
    private const int SamePause = 400;
    /// <summary>In percent of the casts of both spells: the other one can be out of sight.</summary>
    private const int MostlyFollows = 80;

    private Dictionary<uint, AmbientFollow> FindFollows()
    {
        int CountOf(uint spell) => Actions.TryGetValue(AmbientKey.Of(spell), out var seen) ? seen.Count : 0;
        var result = new Dictionary<uint, AmbientFollow>();
        // with the longest pause first: a chain hangs on its first spell
        foreach (var ((first, then), pauses) in Pauses.OrderByDescending(p => p.Value.Average()))
            if (pauses.Count >= MinFollows && pauses.Max() - pauses.Min() <= SamePause && pauses.Count * 100 >= Math.Max(CountOf(first), CountOf(then)) * MostlyFollows &&
                !result.ContainsKey(first) && result.Values.All(f => f.First != then))
                result.TryAdd(then, new AmbientFollow(first, (pauses.Min() + pauses.Max()) / 2, pauses.Count));
        return result;
    }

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
    /// <summary>Lines of two creatures this close are a talk.</summary>
    private const int TalkTime = 8000;
    /// <summary>The line at the beginning of a fight can come before it.</summary>
    private const int BeforeAggro = 1500;
    /// <summary>A script waits rarely longer than that for its next step.</summary>
    private const int MaxFollow = 10000;

    private readonly IDbcSpellService spells;

    public AmbientObserver(IDbcSpellService spells)
    {
        this.spells = spells;
    }

    private sealed class Unit
    {
        public required string Guid { get; init; }
        public required AmbientRecord Record { get; init; }
        /// <summary>null = it fights</summary>
        public long? PeaceSince;
        public long LastSeen;
        public long AnswersUntil;
        public Dictionary<AmbientKey, long> Last { get; } = new();
        public string? LastLine;
    }

    public IReadOnlyList<AmbientRecord> Observe(IReadOnlyList<SniffEventCollector> sniffs, uint? onlyEntry)
    {
        var records = new Dictionary<uint, AmbientRecord>();
        foreach (var sniff in sniffs)
            Observe(sniff, onlyEntry, records);
        foreach (var record in records.Values)
            if (record.Actions.TryGetValue(AmbientKey.Emotes, out var emotes) && emotes.Emotes.Keys.All(record.EmotesOfLines.Contains))
                record.Actions.Remove(AmbientKey.Emotes);
        return records.Values.ToList();
    }

    private void Observe(SniffEventCollector sniff, uint? onlyEntry, Dictionary<uint, AmbientRecord> records)
    {
        var entryOf = sniff.Objects.GroupBy(o => o.Value.Guid).ToDictionary(o => o.Key, o => o.First().Key.Entry);
        var units = new Dictionary<string, Unit>();
        var spoken = sniff.Events.Where(IsLine).ToList();
        var fightsOf = sniff.Events.Where(e => e is { Type: SniffEventType.CombatEnter, Guid: not null }).ToLookup(e => e.Guid!, e => e.TimeMs);
        foreach (var e in sniff.Events)
        {
            if (e.Guid == null || e.Entry is not { } entry || !e.IsOfCreature || onlyEntry.HasValue && entry != onlyEntry)
                continue;
            if (!records.TryGetValue(entry, out var record))
                record = records[entry] = new AmbientRecord { Entry = entry };
            if (!units.TryGetValue(e.Guid, out var unit))
                unit = units[e.Guid] = new Unit { Guid = e.Guid, Record = record, PeaceSince = e.InCombat == true ? null : e.TimeMs };
            unit.LastSeen = e.TimeMs;
            var inPeace = unit.PeaceSince.HasValue && e.InCombat != true;
            if (e is { Type: SniffEventType.Chat, Emote: > 0 and var gesture })
                record.EmotesOfLines.Add((uint)gesture);
            switch (e.Type)
            {
                case SniffEventType.CombatEnter:
                    EndPeace(unit);
                    unit.PeaceSince = null;
                    unit.Last.Clear();
                    unit.LastLine = null;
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
                    if (Add(record, unit, e, AmbientKey.Emotes) is { } seen)
                        seen.Emotes[(uint)emote] = seen.Emotes.GetValueOrDefault((uint)emote) + 1;
                    break;
                }
                case SniffEventType.SpellCast when e.Spell is { } spell and not CombatObserver.SpellDazed && inPeace && e.Triggered != true && e.ByPlayer != true && !spells.IsNoCombatSpell(spell):
                {
                    if (Add(record, unit, e, AmbientKey.Of(spell)) is not { } seen)
                        break;
                    foreach (var (before, time) in unit.Last)
                        if (before.Kind == AmbientKind.Spell && before.Spell != spell && e.TimeMs - time <= MaxFollow)
                            if (record.Pauses.TryGetValue((before.Spell, spell), out var pauses))
                                pauses.Add((int)(e.TimeMs - time));
                            else
                                record.Pauses[(before.Spell, spell)] = [(int)(e.TimeMs - time)];
                    var target = e.Target ?? (e.Targets is { Count: 1 } targets ? targets[0] : null);
                    if (target == null || target == e.Guid)
                        seen.OnSelf++;
                    else if (entryOf.TryGetValue(target, out var targetEntry) && targetEntry != 0)
                        seen.TargetEntries[targetEntry] = seen.TargetEntries.GetValueOrDefault(targetEntry) + 1;
                    break;
                }
                case SniffEventType.Chat when inPeace && IsForAll(e) && e.TimeMs >= unit.AnswersUntil && !fightsOf[e.Guid].Any(start => start >= e.TimeMs && start - e.TimeMs <= BeforeAggro):
                {
                    if (Add(record, unit, e, AmbientKey.Lines) is not { } seen)
                        break;
                    seen.AddLine(e, unit.LastLine);
                    unit.LastLine = e.Text;
                    if (IsInTalk(spoken, e))
                        seen.InTalk++;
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

    private static bool IsLine(SniffEvent e) => e.Type == SniffEventType.Chat && !string.IsNullOrEmpty(e.Text) && e.IsOfCreature;

    // warnings and whispers are for one player: something the player does makes them
    private static bool IsForAll(SniffEvent e) => IsLine(e) && (CreatureTextType?)e.ChatType is null or CreatureTextType.Say or CreatureTextType.Yell or CreatureTextType.Emote;

    private static bool IsInTalk(List<SniffEvent> spoken, SniffEvent line)
    {
        var at = spoken.BinarySearch(line, ByPacket);
        for (int i = at - 1; i >= 0 && line.TimeMs - spoken[i].TimeMs <= TalkTime; --i)
            if (spoken[i].Guid != line.Guid)
                return true;
        for (int i = at + 1; i < spoken.Count && spoken[i].TimeMs - line.TimeMs <= TalkTime; ++i)
            if (spoken[i].Guid != line.Guid)
                return true;
        return false;
    }

    private static readonly Comparer<SniffEvent> ByPacket = Comparer<SniffEvent>.Create((a, b) => a.Packet.CompareTo(b.Packet));

    private static void EndPeace(Unit unit)
    {
        if (unit.PeaceSince is { } since && unit.LastSeen > since)
        {
            unit.Record.SeenFor.Add(unit.LastSeen - since);
            unit.Record.LongestSight[unit.Guid] = Math.Max(unit.Record.LongestSight.GetValueOrDefault(unit.Guid), unit.LastSeen - since);
        }
    }

    private static AmbientObservation? Add(AmbientRecord record, Unit unit, SniffEvent e, AmbientKey what)
    {
        bool again = unit.Last.TryGetValue(what, out var before);
        if (again && e.TimeMs - before < MinInterval)
            return null;
        unit.Last[what] = e.TimeMs;
        if (!record.Actions.TryGetValue(what, out var seen))
            seen = record.Actions[what] = new AmbientObservation();
        if (again)
            seen.Intervals.Add((int)(e.TimeMs - before));
        seen.Count++;
        seen.Units.Add(e.Guid!);
        seen.Packets.Add(e.Packet);
        return seen;
    }
}
