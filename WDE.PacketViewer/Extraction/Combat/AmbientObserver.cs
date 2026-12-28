using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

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
        var hits = new SpellHitObserver(sniff.ObjectsByGuid(), entry => onlyEntry.HasValue && entry != onlyEntry ? null : RecordOf(entry).Hits, spells, withPlayers: true);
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
