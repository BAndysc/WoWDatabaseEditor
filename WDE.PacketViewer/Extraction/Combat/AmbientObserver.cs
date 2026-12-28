using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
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
    /// <summary>What each creature says, by its guid.</summary>
    private readonly Dictionary<string, HashSet<string>> linesOf = new();

    /// <summary>The creatures which have other lines than the rest of their entry: not one line of several of them is said by two.</summary>
    /// <returns>their guids, empty = they share lines, or nobody can tell yet</returns>
    public IReadOnlyCollection<string> UnitsWithOwnLines()
    {
        var talkative = linesOf.Where(l => l.Value.Count >= FewLines).ToList();
        return talkative.Count > 1 && talkative.Sum(l => l.Value.Count) == talkative.SelectMany(l => l.Value).Distinct().Count() ? [.. talkative.Select(l => l.Key)] : [];
    }

    /// <summary>How many lines were said while others spoke next to it.</summary>
    public int InTalk { get; set; }

    /// <summary>The lines belong to a scene: others answer, or they come in the same order.</summary>
    public bool IsScene => InTalk * 2 > Count || Lines.Count >= FewLines && IsMonologue || Lines.Values.All(l => l.Count == 1);

    private bool IsMonologue => followedBy.Count > 0 && followedBy.GroupBy(f => f.Key.line).Sum(g => g.Max(f => f.Value)) >= followedBy.Values.Sum() * SameNext;

    public void AddLine(SniffEvent e, string? before)
    {
        Lines[e.Text!] = Lines.TryGetValue(e.Text!, out var said) ? (said.First, said.Count + 1) : (e, 1);
        if (!linesOf.TryGetValue(e.Guid ?? "", out var own))
            own = linesOf[e.Guid ?? ""] = new HashSet<string>();
        own.Add(e.Text!);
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

    private const int ManyPauses = 20;
    /// <summary>The longest of the usual pauses is so many times the shortest one.</summary>
    private const int UsualSpread = 3;
    /// <summary>In percent of the pauses.</summary>
    private const int MostPauses = 80;
    /// <summary>The first of so many can be too short.</summary>
    private const int ShortOutliers = 20;

    /// <summary>Of an irregular action whose pauses are nearly all close to each other: a timer which was interrupted a few times. null = it is regular, or there is no such timer.</summary>
    public TimeRange? RegularPauses
    {
        get
        {
            if (Intervals.Count < ManyPauses || !IsIrregular)
                return null;
            var sorted = Intervals.Order().ToList();
            var first = sorted.Count / ShortOutliers;
            var last = sorted.FindLastIndex(pause => pause <= sorted[first] * UsualSpread);
            return Amounts.IsAtLeast(last - first + 1, sorted.Count, MostPauses) ? new TimeRange(sorted[first], sorted[last]) : null;
        }
    }

    /// <summary>From the last death of another creature, each time when there was one before it.</summary>
    internal List<int> SinceDeath { get; } = new();
    /// <summary>After how many deaths: several creatures can do it after one.</summary>
    private int deaths;
    private long? lastDeathAt;

    internal void AddSinceDeath(long time, long death)
    {
        SinceDeath.Add((int)(time - death));
        if (lastDeathAt != death)
            deaths++;
        lastDeathAt = death;
    }

    private const int EnoughDeaths = 3;
    /// <summary>In milliseconds: a script waits always the same time.</summary>
    private const int DeathSpread = 1000;
    /// <summary>It always came so long after a creature died, but the first time: the death starts it, and no timer. null = no</summary>
    public TimeRange? AfterDeath => deaths >= EnoughDeaths && Count - SinceDeath.Count <= 1 && TimeRange.Of(SinceDeath) is { } after && after.Max - after.Min <= DeathSpread ? after : null;

    /// <summary>How many times creatures began with it: in sight and outside of fights, without a break.</summary>
    internal int Runs { get; set; }
    /// <summary>How long the creatures which did it were in sight, all the time.</summary>
    internal List<long> SeenFor { get; } = new();
    /// <summary>How long the creatures were in sight before they did it the first time.</summary>
    internal List<int> SilentBefore { get; } = new();
    /// <summary>How long they were in sight after the last time.</summary>
    internal List<int> SilentAfter { get; } = new();

    /// <summary>How many times each creature did it from its spawn to its despawn.</summary>
    internal List<int> TimesInLife { get; } = new();
    private const int EnoughLives = 5;
    /// <summary>All creatures did it so many times, and then were silent for longer than any pause: steps of a list, no endless timer. null = no such number</summary>
    public int? TimesOfAll => TimesInLife.Count >= EnoughLives && TimesInLife[0] is > 1 and var times && TimesInLife.TrueForAll(t => t == times) &&
                              SilentAfter.Min() > Intervals.Max() ? times : null;

    private const int MinStops = 3;
    /// <summary>A silence of so many of its longest pauses is no pause of the timer.</summary>
    private const int LongSilence = 3;
    /// <summary>Creatures in sight for long do it a few times, and not before nor after: something starts it, and no timer.</summary>
    public bool Stops => Intervals.Count > 0 && Intervals.Max() * LongSilence is var longest && SilentBefore.Count(ms => ms > longest) + SilentAfter
        .Count(ms => ms > longest) is >= MinStops and var silences && silences >= Runs;
    public int LongestSilence => SilentBefore.Concat(SilentAfter).DefaultIfEmpty().Max();

    /// <summary>With fewer creatures it can be a part of a scene.</summary>
    private const int BuffedUnits = 3;
    /// <summary>Each of them casts a long buff on itself, and not again before it is over. Nor were they without it for long.</summary>
    public bool IsOwnBuff(int durationMs) => Units.Count >= BuffedUnits && OnSelf == Count && Intervals.All(pause => pause >= durationMs / 2) &&
        SilentBefore.Count(ms => ms > durationMs) * 2 <= Units.Count;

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

/// <summary>A cast outside of fights which answers a hit.</summary>
/// <param name="Reaction">to what, and when</param>
/// <param name="Seen">the casts</param>
public readonly record struct AmbientAnswer(SpellReaction Reaction, AmbientObservation Seen)
{
    /// <summary>An event of the hit in the script of the creature does it. When a player clicks, the scene of the click does it, and some spells cast the other one on their own.</summary>
    public bool IsOfScript(IDbcSpellService spells) => Reaction is { ByClick: false, GoesOn: false, IsChain: false } && (spells.SpellCount == 0 || spells.Exists(Reaction.Spell)) && !IsOfSpell(spells) &&
                                                       (Seen.MostFrequentTarget != null || !spells.NeedsTarget(Reaction.Spell));
    /// <summary>The spell of the hit casts it.</summary>
    public bool IsOfSpell(IDbcSpellService spells) => spells.TriggeredSpells(Reaction.To).Contains(Reaction.Spell);
}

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

    /// <summary>What they cast because a spell of somebody else hit them: no timer does it, so it is no action.</summary>
    public IReadOnlyDictionary<uint, AmbientAnswer> Answers { get; internal set; } = new Dictionary<uint, AmbientAnswer>();
    internal SpellReactions Hits { get; } = new();
    public bool WasHitBy(uint spell) => Hits.WasHitBy(spell);

    /// <summary>The casts of each creature without a break.</summary>
    internal List<List<TimedCast>> Runs { get; } = new();
    /// <summary>The spells which share one timer.</summary>
    public IReadOnlyList<SpellChoice> Choices => choices ??= SpellChoices.Find(Runs);
    private IReadOnlyList<SpellChoice>? choices;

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
            if (pauses.Count >= MinFollows && pauses.Max() - pauses.Min() <= SamePause && Amounts.IsAtLeast(pauses.Count, Math.Max(CountOf(first), CountOf(then)), MostlyFollows) &&
                !result.ContainsKey(first) && result.Values.All(f => f.First != then))
                result.TryAdd(then, new AmbientFollow(first, (pauses.Min() + pauses.Max()) / 2, pauses.Count));
        return result;
    }

    /// <summary>A buff which each casts on itself. The most creatures which could do it in the time of the buff did.</summary>
    private bool IsOwnBuff(AmbientObservation seen, int durationMs) =>
        seen.IsOwnBuff(durationMs) && seen.SeenFor.Count(ms => ms > durationMs) is var with && SeenFor.Count(ms => ms > durationMs) <= with * 2;

    /// <returns>null = it is no buff which the creatures cast on themselves</returns>
    public int? BuffDurationOf(AmbientKey key, AmbientObservation seen, IDbcSpellService spells) =>
        key.Kind == AmbientKind.Spell && spells.BuffDurationOf(key.Spell) is { } duration && IsOwnBuff(seen, duration) ? duration : null;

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
    /// <summary>The events of a script which are due run in one update of the creature.</summary>
    private const int SameUpdateMs = 10;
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
        public required long SeenSince { get; init; }
        /// <summary>null = it fights</summary>
        public long? PeaceSince;
        public long LastSeen;
        public long AnswersUntil;
        /// <summary>When it saw an enemy: what it does then is of the fight, though the client is not told yet that it fights.</summary>
        public long? ReactedAt;
        public Dictionary<AmbientKey, long> Last { get; } = new();
        public string? LastLine;
        /// <summary>The player saw its spawn: how many times it did something since. null = it was there before</summary>
        public Dictionary<AmbientKey, int>? TimesSinceSpawn;
        /// <summary>What it cast since then, a part of the record.</summary>
        public List<TimedCast>? Run;
    }

    public IReadOnlyList<AmbientRecord> Observe(IReadOnlyList<SniffEventCollector> sniffs, uint? onlyEntry)
    {
        var records = new Dictionary<uint, AmbientRecord>();
        foreach (var sniff in sniffs)
            Observe(sniff, onlyEntry, records);
        foreach (var record in records.Values)
        {
            var answers = new Dictionary<uint, AmbientAnswer>();
            foreach (var reaction in record.Hits.Find())
                if (record.Actions.Remove(AmbientKey.Of(reaction.Spell), out var seen))
                    answers[reaction.Spell] = new AmbientAnswer(reaction, seen);
            record.Answers = answers;
            foreach (var run in record.Runs)
                run.RemoveAll(cast => record.Answers.ContainsKey(cast.Spell));
            if (record.Actions.TryGetValue(AmbientKey.Emotes, out var emotes) && emotes.Emotes.Keys.All(record.EmotesOfLines.Contains))
                record.Actions.Remove(AmbientKey.Emotes);
        }
        return records.Values.ToList();
    }

    private void Observe(SniffEventCollector sniff, uint? onlyEntry, Dictionary<uint, AmbientRecord> records)
    {
        var entryOf = sniff.Objects.GroupBy(o => o.Value.Guid).ToDictionary(o => o.Key, o => o.First().Key.Entry);
        var units = new Dictionary<string, Unit>();
        var spoken = sniff.Events.Where(IsLine).ToList();
        SniffEvent? lastDeath = null;
        var fightsOf = sniff.Events.Where(e => e is { Type: SniffEventType.CombatEnter, Guid: not null }).ToLookup(e => e.Guid!, e => e.TimeMs);
        var hits = new SpellHits(sniff.ObjectsByGuid(), entry => onlyEntry.HasValue && entry != onlyEntry ? null : RecordOf(entry).Hits, spells, withPlayers: true);
        AmbientRecord RecordOf(uint entry) => records.TryGetValue(entry, out var record) ? record : records[entry] = new AmbientRecord { Entry = entry };

        foreach (var e in sniff.Events)
        {
            hits.Add(e);
            if (e.Type == SniffEventType.Death)
                lastDeath = e;
            if (e.Guid == null || e.Entry is not { } entry || !e.IsOfCreature || onlyEntry.HasValue && entry != onlyEntry)
                continue;
            var record = RecordOf(entry);
            if (!units.TryGetValue(e.Guid, out var unit))
                unit = units[e.Guid] = new Unit { Guid = e.Guid, Record = record, SeenSince = e.TimeMs, PeaceSince = e.InCombat == true ? null : e.TimeMs };
            unit.LastSeen = e.TimeMs;
            var inPeace = unit.PeaceSince.HasValue && e.InCombat != true;
            // the answer can have more lines
            if (IsLine(e) && e.TimeMs < unit.AnswersUntil)
                unit.AnswersUntil = Math.Max(unit.AnswersUntil, e.TimeMs + TalkTime);
            if (e is { Type: SniffEventType.Chat, Emote: > 0 and var gesture })
                record.EmotesOfLines.Add((uint)gesture);
            if (e is { Type: SniffEventType.SpellCast, Spell: { } own, ByPlayer: not true } && e.Triggered != true)
                record.Hits.AddCast(e.Guid, own, e.TimeMs);
            switch (e.Type)
            {
                case SniffEventType.CombatEnter:
                    EndPeace(unit);
                    unit.PeaceSince = null;
                    unit.Last.Clear();
                    unit.LastLine = null;
                    break;
                case SniffEventType.AiReaction:
                    unit.ReactedAt = e.TimeMs;
                    break;
                case SniffEventType.CombatExit:
                    unit.PeaceSince = e.TimeMs;
                    break;
                case SniffEventType.Spawn:
                    unit.TimesSinceSpawn = new Dictionary<AmbientKey, int>();
                    break;
                case SniffEventType.Death or SniffEventType.Despawn or SniffEventType.OutOfRange:
                    EndPeace(unit);
                    if (e.Type == SniffEventType.Despawn && unit.TimesSinceSpawn != null)
                        foreach (var (what, times) in unit.TimesSinceSpawn)
                            record.Actions[what].TimesInLife.Add(times);
                    units.Remove(e.Guid);
                    break;
                case SniffEventType.Emote when e.Emote is > 0 and var emote && inPeace && e.TimeMs >= unit.AnswersUntil:
                {
                    if (Add(record, unit, e, AmbientKey.Emotes) is { } seen)
                        seen.Emotes[(uint)emote] = seen.Emotes.GetValueOrDefault((uint)emote) + 1;
                    break;
                }
                case SniffEventType.SpellCast when e.Spell is { } spell and not CombatObserver.SpellDazed && inPeace && e.TimeMs >= unit.AnswersUntil
                    && !(e.TimeMs - unit.ReactedAt <= SameUpdateMs) && e.Triggered != true && e.ByPlayer != true && !spells.IsNoTimerSpell(spell):
                {
                    if (Add(record, unit, e, AmbientKey.Of(spell)) is not { } seen)
                        break;
                    // (what appears after it can't know of it)
                    if (lastDeath != null && lastDeath.Guid != e.Guid && lastDeath.TimeMs >= unit.SeenSince && e.TimeMs - lastDeath.TimeMs <= MaxFollow)
                        seen.AddSinceDeath(e.TimeMs, lastDeath.TimeMs);
                    if (unit.Run == null)
                        record.Runs.Add(unit.Run = []);
                    unit.Run.Add(new TimedCast(spell, e.TimeMs));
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

    /// <summary>In a text: it is said to somebody.</summary>
    private const string PlayerName = "$n";

    // warnings, whispers and lines with a name are for one player: something the player does makes them
    private static bool IsForAll(SniffEvent e) => IsLine(e) && !e.Text!.Contains(PlayerName, StringComparison.OrdinalIgnoreCase) && (CreatureTextType?)e.ChatType is null or CreatureTextType.Say or CreatureTextType.Yell or CreatureTextType.Emote;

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
        unit.Run = null;
        foreach (var (what, last) in unit.Last)
        {
            var seen = unit.Record.Actions[what];
            seen.SilentAfter.Add((int)(unit.LastSeen - last));
            if (unit.PeaceSince is { } begin && unit.LastSeen > begin)
                seen.SeenFor.Add(unit.LastSeen - begin);
        }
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
        else
        {
            seen.Runs++;
            if (unit.PeaceSince is { } since)
                seen.SilentBefore.Add((int)(e.TimeMs - since));
        }
        if (unit.TimesSinceSpawn is { } times)
            times[what] = times.GetValueOrDefault(what) + 1;
        seen.Count++;
        seen.Units.Add(e.Guid!);
        seen.Packets.Add(e.Packet);
        return seen;
    }
}
