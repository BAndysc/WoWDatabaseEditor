using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Extraction.Movement;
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
    /// <summary>From a cast to the death of its target: it can be a slow missile.</summary>
    internal const int DiesAfterMs = 3000;
    /// <summary>The events of a script which are due run in one update of the creature.</summary>
    private const int SameUpdateMs = 10;
    /// <summary>In milliseconds: who holds something for longer does not hold it for an emote.</summary>
    private const int MaxHeldMs = 15_000;
    /// <summary>A script waits rarely longer than that for its next step.</summary>
    private const int MaxFollow = 10000;

    /// <summary>A creature at the edge of the sight comes and goes: what it does in so short a time out of sight is hardly missed.</summary>
    private const int ShortlyAwayMs = 10_000;
    /// <summary>A pause is so many times longer than the time out of sight in it, or something can be missing.</summary>
    private const int PauseToAway = 3;

    /// <summary>A step of a script takes always about the same time.</summary>
    private const int MaxStepSpreadMs = 1000;
    /// <summary>So soon after a walk it casts what it went for.</summary>
    private const int AfterArrivalMs = 2000;
    /// <summary>The client is told about a death a little later.</summary>
    private const int DeathMs = 250;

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
        /// <summary>What it did before it was out of sight for a moment, and for how long it was since then.</summary>
        public Dictionary<AmbientKey, (long TimeMs, long AwayMs)>? BeforeAway;
        public string? LastLine;
        /// <summary>When it cast each of the spells, until their auras end.</summary>
        public Dictionary<uint, long> CastAuras { get; } = [];
        /// <summary>The endless channel which it keeps up, and since when the player knows of it.</summary>
        public TimedCast? Channel;
        /// <summary>The player saw its spawn: how many times it did something since. null = it was there before</summary>
        public Dictionary<AmbientKey, int>? TimesSinceSpawn;
        /// <summary>What it cast since then, a part of the record.</summary>
        public List<TimedCast>? Run;
    }

    /// <param name="sniffs">to read</param>
    /// <param name="onlyEntry">null = all creatures</param>
    /// <param name="atStops">what creatures do at the stops of their paths: no timer makes it. null = not known</param>
    public IReadOnlyList<AmbientRecord> Observe(IReadOnlyList<SniffEventCollector> sniffs, uint? onlyEntry, IReadOnlySet<SniffPacket>? atStops = null)
    {
        var records = new Dictionary<uint, AmbientRecord>();
        var ofDeaths = new DeathAnswerFinder(sniffs).PacketsOf(onlyEntry);
        for (int i = 0; i < sniffs.Count; ++i)
        {
            var sniff = i;
            new SniffPass(sniffs[i], onlyEntry, records, spells, packet => ofDeaths.Contains(new SniffPacket(sniff, packet)) || atStops?.Contains(new SniffPacket(sniff, packet)) == true).Observe();
        }
        var lines = new HitLineFinder(sniffs);
        foreach (var record in records.Values)
        {
            record.LinesOfHits = lines.Find(record.Entry);
            record.EndsOfHits = lines.FindEnds(record.Entry);
            var answers = new Dictionary<uint, AmbientAnswer>();
            foreach (var reaction in record.Hits.Find())
                if (record.Actions.Remove(AmbientKey.Of(reaction.Spell), out var seen))
                    answers[reaction.Spell] = new AmbientAnswer(reaction, seen) { IsItsLast = record.EndsOfHits.Any(end => end.Hit == reaction.To) };
            record.Answers = answers;
            var casts = record.Actions.Keys.Where(a => a.Kind == AmbientKind.Spell).Select(a => a.Spell).ToList();
            record.StepsOfAnswers = [.. record.Hits.StepsAfter(answers.Keys, casts).Where(step => step.After.Length <= MaxStepSpreadMs)];
            foreach (var step in record.StepsOfAnswers)
                record.Actions.Remove(AmbientKey.Of(step.Spell));
            record.AnswersToSeveral = [.. casts.SelectMany(record.TakeAnswersToSeveral)];
            record.EndlessChannels = FindChannels(record);
            foreach (var channel in record.EndlessChannels)
                record.Actions.Remove(AmbientKey.Of(channel.Spell));
            foreach (var run in record.Runs)
                run.RemoveAll(cast => !record.Actions.ContainsKey(AmbientKey.Of(cast.Spell)));
            if (record.Actions.TryGetValue(AmbientKey.Emotes, out var emotes) && emotes.Emotes.Keys.All(record.EmotesOfLines.Contains))
                record.Actions.Remove(AmbientKey.Emotes);
            else if (emotes != null && (record.EmotesOfHits = record.FindEmotesOfHits(emotes)) != null)
                record.Actions.Remove(AmbientKey.Emotes);
        }
        return records.Values.ToList();
    }

    private List<EndlessChannel> FindChannels(AmbientRecord record)
    {
        List<EndlessChannel> channels = [.. record.ChannelSights.Keys.Concat(record.Actions.Keys.Where(a => a.Kind == AmbientKind.Spell && spells.IsEndlessChannel(a.Spell)).Select(a => a.Spell)).Distinct().Order()
            .Where(spell => !record.Answers.ContainsKey(spell) && !record.TriggeredChannels.Contains(spell))
            .Select(spell => EndlessChannel.Find(spell, record.ChannelSights.GetValueOrDefault(spell), record.Actions.GetValueOrDefault(AmbientKey.Of(spell)), record.SeenIdle) is { } channel ? channel with { After = record.SpellRightBefore(spell) } : null).OfType<EndlessChannel>()];
        // each creature has only one
        var units = channels.SelectMany(c => c.Units).ToHashSet();
        return [.. channels.Select(c => c with { Others = c.Others + units.Count(unit => !c.Units.Contains(unit) && !record.SeenIdle.Contains(unit)) })];
    }

    /// <summary>One sniff, event by event.</summary>
    private sealed class SniffPass
    {
        private readonly IDbcSpellService spells;
        private readonly uint? onlyEntry;
        private readonly Func<int, bool>? isAtStop;
        private readonly Dictionary<uint, AmbientRecord> records;
        private readonly IReadOnlyList<SniffEvent> events;
        private readonly Dictionary<string, uint> entryOf;
        private readonly List<SniffEvent> spoken;
        private readonly ILookup<string, long> fightsOf, deathsOf, ridesOf;
        private readonly ILookup<string, SniffEvent> soundsOf;
        /// <summary>The changes of the equipment.</summary>
        private readonly ILookup<string, SniffEvent> equipmentOf;
        private readonly SpellHitObserver hits;
        private readonly ChannelledTargets targets;
        private readonly Dictionary<string, Unit> units = new();
        /// <summary>The ones which were out of sight last, in peace.</summary>
        private readonly Dictionary<string, Unit> away = new();
        private SniffEvent? lastDeath;
        /// <summary>The last way of each creature.</summary>
        private readonly Dictionary<string, ActorWay> ways = [];

        /// <param name="sniff">the one to read</param>
        /// <param name="onlyEntry">null = all creatures</param>
        /// <param name="records">by the entry, what was seen is added to them</param>
        /// <param name="spells">for what the spells do</param>
        /// <param name="isAtStop">the packet is a part of a stop of a path, or an answer to a death: no timer makes it</param>
        public SniffPass(SniffEventCollector sniff, uint? onlyEntry, Dictionary<uint, AmbientRecord> records, IDbcSpellService spells, Func<int, bool>? isAtStop)
        {
            this.isAtStop = isAtStop;
            this.onlyEntry = onlyEntry;
            this.records = records;
            this.spells = spells;
            events = sniff.Events;
            entryOf = sniff.Objects.GroupBy(o => o.Value.Guid).ToDictionary(o => o.Key, o => o.First().Key.Entry);
            spoken = events.Where(IsLine).ToList();
            fightsOf = events.Where(e => e is { Type: SniffEventType.CombatEnter, Guid: not null }).ToLookup(e => e.Guid!, e => e.TimeMs);
            deathsOf = events.Where(e => e is { Type: SniffEventType.Death, Guid: not null }).ToLookup(e => e.Guid!, e => e.TimeMs);
            ridesOf = events.Where(e => e is { Type: SniffEventType.VehicleEnter or SniffEventType.VehicleExit, Guid: not null }).ToLookup(e => e.Guid!, e => e.TimeMs);
            soundsOf = events.Where(e => e is { Type: SniffEventType.Sound or SniffEventType.ObjectSound, Guid: not null, Sound: > 0 }).ToLookup(e => e.Guid!);
            equipmentOf = events.Where(e => e is { Type: SniffEventType.EquipmentChanged, Guid: not null, Equipment: not null }).ToLookup(e => e.Guid!);
            var objects = sniff.ObjectsByGuid();
            targets = new ChannelledTargets(objects);
            hits = new SpellHitObserver(objects, entry => IsLeftOut(entry) ? null : RecordOf(entry).Hits, spells, withPlayers: true);
        }

        public void Observe()
        {
            foreach (var e in events)
            {
                hits.Add(e);
                if (e.Guid != null && ActorWay.Of(e) is { } way)
                    ways[e.Guid] = way;
                if (e.Type == SniffEventType.Death)
                    lastDeath = e;
                if (e is { Guid: { } guid, Entry: { } entry, IsOfCreature: true } && !IsLeftOut(entry))
                    Add(e, guid, RecordOf(entry));
            }
            foreach (var unit in units.Values)
                EndPeace(unit);
        }

        /// <summary>The place where the spell lands is more exact than the last way of its target.</summary>
        /// <returns>null = nobody knows where they are</returns>
        private float? YardsTo(string target, SniffEvent cast)
        {
            if (!ways.TryGetValue(cast.Guid!, out var from))
                return null;
            var place = cast.Target == null ? ScenePosition.Of(cast.Position) : null;
            place ??= ways.TryGetValue(target, out var to) ? to.PlaceAt(cast.TimeMs) : null;
            return place is { } at ? from.PlaceAt(cast.TimeMs).DistanceTo(at) : null;
        }

        /// <returns>null = it was away for too long</returns>
        private static Dictionary<AmbientKey, (long, long)>? Remember(Unit before, long timeMs)
        {
            if (timeMs - before.LastSeen is not (<= ShortlyAwayMs and var gone))
                return null;
            var known = before.BeforeAway?.ToDictionary(k => k.Key, k => (k.Value.TimeMs, k.Value.AwayMs + gone)) ?? [];
            foreach (var (what, last) in before.Last)
                known[what] = (last, gone);
            return known;
        }

        private bool IsLeftOut(uint entry) => onlyEntry is { } only && entry != only;

        private AmbientRecord RecordOf(uint entry) => records.TryGetValue(entry, out var record) ? record : records[entry] = new AmbientRecord { Entry = entry };

        private void Add(SniffEvent e, string guid, AmbientRecord record)
        {
            if (!units.TryGetValue(guid, out var unit))
            {
                unit = units[guid] = new Unit { Guid = guid, Record = record, SeenSince = e.TimeMs, PeaceSince = e.InCombat == true ? null : e.TimeMs };
                if (away.Remove(guid, out var before) && e is { Type: SniffEventType.InRange, InCombat: not true })
                    unit.BeforeAway = Remember(before, e.TimeMs);
            }
            unit.LastSeen = e.TimeMs;
            // the answer can have more lines
            if (IsLine(e) && e.TimeMs < unit.AnswersUntil)
                unit.AnswersUntil = Math.Max(unit.AnswersUntil, e.TimeMs + TalkTime);
            if (e is { Type: SniffEventType.Chat, Emote: > 0 and var gesture })
                record.EmotesOfLines.Add((uint)gesture);
            if (e is { Type: SniffEventType.SpellCast, Spell: { } own, ByPlayer: not true, Triggered: not true })
                record.Hits.AddCast(guid, own, e.TimeMs);

            if (e.Type is SniffEventType.InRange or SniffEventType.Spawn)
                AddSight(e, unit);
            else if (e is { Type: SniffEventType.SpellCast, Spell: { } channel } && spells.IsEndlessChannel(channel))
            {
                if (e.Triggered == true)
                    record.TriggeredChannels.Add(channel);
                EndChannel(unit, e.TimeMs);
                unit.Channel = new TimedCast(channel, e.TimeMs);
            }
            else if (e is { Type: SniffEventType.ChannelEnd, Spell: { } over } && unit.Channel?.Spell == over && unit.PeaceSince.HasValue)
            {
                record.SightsOf(over).Ends++;
                EndChannel(unit, e.TimeMs);
            }

            if (e.Type.IsQuest() || e.Type.IsGossip())
                unit.AnswersUntil = e.TimeMs + AnswerTime;
            else if (!AddChange(e, unit) && unit.PeaceSince.HasValue && e.InCombat != true && e.TimeMs >= unit.AnswersUntil && isAtStop?.Invoke(e.Packet) != true)
                AddAction(e, unit);
        }

        /// <summary>Whether it channels something when it comes into sight.</summary>
        private void AddSight(SniffEvent e, Unit unit)
        {
            var (guid, record) = (unit.Guid, unit.Record);
            if (e.Channels is not var (spell, target, targetGuid) || !spells.IsEndlessChannel(spell))
            {
                if (e.Type == SniffEventType.InRange && e.InCombat != true)
                    record.SeenIdle.Add(guid);
                return;
            }
            unit.Channel = new TimedCast(spell, e.TimeMs);
            var sights = record.SightsOf(spell);
            sights.Units.Add(guid);
            sights.Packets.Add(e.Packet);
            if (e.Type == SniffEventType.Spawn)
                sights.AtSpawn++;
            if (targetGuid != null && targets.Find(guid, targetGuid) is { } farther)
                sights.Farther[guid] = farther;
            if (targetGuid != null && targets.YardsBetween(guid, targetGuid) is { } yards)
                sights.AddYards(yards);
            if (target == null)
                sights.OnSelf++;
            else if (target is > 0 and var entry)
                sights.Targets[entry] = sights.Targets.GetValueOrDefault(entry) + 1;
            else
                sights.OnPlayers++;
        }

        /// <summary>What begins or ends the peace or the life of a creature.</summary>
        /// <returns>false = the event is something else</returns>
        private bool AddChange(SniffEvent e, Unit unit)
        {
            switch (e.Type)
            {
                case SniffEventType.CombatEnter:
                    EndPeace(unit);
                    unit.PeaceSince = null;
                    unit.CastAuras.Clear();
                    unit.Last.Clear();
                    unit.BeforeAway = null;
                    unit.LastLine = null;
                    return true;
                case SniffEventType.AiReaction:
                    unit.ReactedAt = e.TimeMs;
                    return true;
                case SniffEventType.CombatExit:
                    unit.PeaceSince = e.TimeMs;
                    return true;
                case SniffEventType.Spawn:
                    unit.TimesSinceSpawn = new Dictionary<AmbientKey, int>();
                    return true;
                case SniffEventType.Death or SniffEventType.Despawn or SniffEventType.OutOfRange:
                    if (e.Type == SniffEventType.Death)
                        unit.Record.Deaths++;
                    if (e.Type == SniffEventType.Despawn)
                        foreach (var (what, last) in unit.Last)
                            if (e.TimeMs - last <= FightRecorder.FarewellMs)
                            {
                                unit.Record.Actions[what].BeforeDespawn++;
                                unit.Record.Actions[what].DespawnedAfter.Add((int)(e.TimeMs - last));
                            }
                    EndPeace(unit);
                    if (e.Type == SniffEventType.Despawn && unit.TimesSinceSpawn != null)
                        foreach (var (what, times) in unit.TimesSinceSpawn)
                            unit.Record.Actions[what].TimesInLife.Add(times);
                    units.Remove(unit.Guid);
                    if (e.Type == SniffEventType.OutOfRange && unit.PeaceSince.HasValue)
                        away[unit.Guid] = unit;
                    return true;
                default:
                    return false;
            }
        }

        private void AddAction(SniffEvent e, Unit unit)
        {
            switch (e.Type)
            {
                case SniffEventType.Emote when e.Emote is > 0 and var emote:
                    if (AddSeen(unit, e, AmbientKey.Emotes) is not { } seen)
                        break;
                    seen.AddEmote(unit.Guid, (uint)emote);
                    AddSound(e, seen);
                    AddHeld(e, (uint)emote, seen);
                    AddPauses(e, AmbientKey.Emotes, unit);
                    foreach (var hit in unit.Record.Hits.HitsAt(unit.Guid, e.TimeMs).Concat(unit.Record.Hits.HitsOfPlayersAt(unit.Guid, e.TimeMs)))
                        unit.Record.EmotesAtHits[hit] = unit.Record.EmotesAtHits.GetValueOrDefault(hit) + 1;
                    break;
                case SniffEventType.SpellCast when e.Spell is { } spell and not CombatObserver.SpellDazed
                                                   && e is { Triggered: not true, ByPlayer: not true, WhileControlled: not true } && !spells.IsNoTimerSpell(spell) && !BeginsFight(e, unit) && !IsOfRide(e, unit):
                    if (AddSeen(unit, e, AmbientKey.Of(spell)) is { } cast)
                        AddCast(e, spell, unit, cast);
                    break;
                case SniffEventType.AuraRemoved when e.Spell is { } ended && spells.IsEndlessAura(ended) && unit.CastAuras.Remove(ended, out var castAt):
                    if (unit.Record.Actions.TryGetValue(AmbientKey.Of(ended), out var ofAura))
                        ofAura.AuraKept.Add((int)(e.TimeMs - castAt));
                    break;
                case SniffEventType.Chat when IsForAll(e) && !IsToPlayer(e) && !fightsOf[unit.Guid].Any(start => start >= e.TimeMs && start - e.TimeMs <= BeforeAggro):
                    if (AddSeen(unit, e, AmbientKey.Lines) is not { } said)
                        break;
                    said.AddLine(e, unit.LastLine);
                    unit.LastLine = e.Text;
                    if (IsInTalk(spoken, e))
                        said.InTalk++;
                    break;
            }
        }

        /// <summary>It speaks to a player: something that one did makes it, e.g. the end of a quest.</summary>
        private bool IsToPlayer(SniffEvent e) => e.Target is { } target && target != e.Guid && entryOf.GetValueOrDefault(target) == 0;

        /// <summary>A script plays both, and no visual of the client.</summary>
        private void AddSound(SniffEvent e, AmbientObservation seen)
        {
            foreach (var sound in soundsOf[e.Guid!])
                if (Math.Abs(sound.TimeMs - e.TimeMs) <= SameUpdateMs)
                    seen.Sounds[sound.Sound!.Value] = seen.Sounds.GetValueOrDefault(sound.Sound.Value) + 1;
        }

        /// <summary>What it takes into its hands in that moment.</summary>
        private void AddHeld(SniffEvent e, uint emote, AmbientObservation seen)
        {
            SniffEvent? taken = null;
            foreach (var change in equipmentOf[e.Guid!])
                if (taken != null)
                {
                    if (change.TimeMs - taken.TimeMs is > SameUpdateMs and <= MaxHeldMs and var kept)
                        seen.Held.Add(emote, taken.Equipment!.Value, (int)kept);
                    return;
                }
                else if (Math.Abs(change.TimeMs - e.TimeMs) <= SameUpdateMs)
                    taken = change;
        }

        /// <summary>The packet with the combat flag can be after the cast. (a hit makes some creatures cast, and hostile)</summary>
        private bool BeginsFight(SniffEvent e, Unit unit) =>
            (e.TimeMs - unit.ReactedAt <= SameUpdateMs || fightsOf[unit.Guid].Any(start => start - e.TimeMs is >= 0 and <= SameUpdateMs)) && !unit.Record.Hits.HitsAt(unit.Guid, e.TimeMs).Any();

        /// <summary>It gets on or off a vehicle in that moment: what does that makes it cast, too.</summary>
        private bool IsOfRide(SniffEvent e, Unit unit) => ridesOf[unit.Guid].Any(ride => Math.Abs(ride - e.TimeMs) <= SameUpdateMs);

        /// <summary>How long after the spells of the creature it comes.</summary>
        private static void AddPauses(SniffEvent e, AmbientKey key, Unit unit)
        {
            foreach (var (before, time) in unit.Last)
            {
                if (before.Kind != AmbientKind.Spell || before == key || e.TimeMs - time > MaxFollow)
                    continue;
                if (!unit.Record.Pauses.TryGetValue((before.Spell, key), out var pauses))
                    pauses = unit.Record.Pauses[(before.Spell, key)] = [];
                pauses.Add((int)(e.TimeMs - time));
            }
        }

        private void AddCast(SniffEvent e, uint spell, Unit unit, AmbientObservation seen)
        {
            // (what appears after it can't know of it)
            if (lastDeath != null && lastDeath.Guid != e.Guid && lastDeath.TimeMs >= unit.SeenSince && e.TimeMs - lastDeath.TimeMs <= MaxFollow)
                seen.AddSinceDeath(e.TimeMs, lastDeath.TimeMs);
            // (a corpse has no timers: something else makes it cast)
            if (e.HealthPct != 0)
            {
                if (unit.Run == null)
                    unit.Record.Runs.Add(unit.Run = []);
                unit.Run.Add(new TimedCast(spell, e.TimeMs));
            }
            unit.CastAuras[spell] = e.TimeMs;
            var byPlayers = unit.Record.Hits.HitsOfPlayersAt(unit.Guid, e.TimeMs).ToList();
            foreach (var hit in byPlayers)
                seen.HitsOfPlayers[hit] = seen.HitsOfPlayers.GetValueOrDefault(hit) + 1;
            if (byPlayers.Count > 0)
                seen.AtHitsOfPlayers++;
            // (what comes right before a fight is of the fight)
            if (unit.TimesSinceSpawn is { } since && since.GetValueOrDefault(AmbientKey.Of(spell)) == 1 && unit.PeaceSince == unit.SeenSince
                && !fightsOf[unit.Guid].Any(start => start - e.TimeMs is >= 0 and <= BeforeAggro))
                seen.AfterSpawn.Add((int)(e.TimeMs - unit.SeenSince));
            if (deathsOf[unit.Guid].Any(death => death - e.TimeMs is >= 0 and <= DeathMs))
                seen.AtOwnDeath++;
            AddPauses(e, AmbientKey.Of(spell), unit);

            var target = e.Target ?? (e.Targets is { Count: 1 } targets ? targets[0] : null);
            if (e is { Target: null, Position: [var x, var y, var z] } && seen.Aimed.Count < AmbientObservation.MaxAimed)
            {
                seen.Aimed.Add(new AimedCast(e.Guid!, new Vector3(x, y, z)));
                if (YardsTo(e.Guid!, e) is { } yards)
                    seen.AimedYards.Add(yards);
            }
            if (target == null || target == e.Guid)
                seen.OnSelf++;
            else if (entryOf.TryGetValue(target, out var targetEntry) && targetEntry != 0)
            {
                var yards = YardsTo(target, e);
                seen.AddTarget(e.Guid!, target, targetEntry, yards);
                if (yards is { } near && ways[e.Guid!] is { Places.Count: > 1 } way && e.TimeMs - way.ArrivesMs is >= -DeathMs and <= AfterArrivalMs)
                    seen.YardsAtArrival.Add(near);
                if (deathsOf[target].Any(death => death - e.TimeMs is >= 0 and <= DiesAfterMs))
                    seen.TargetsDied++;
            }
            else
                seen.OnPlayers++;
        }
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

    private static void EndChannel(Unit unit, long timeMs)
    {
        if (unit.Channel is var (spell, since))
            unit.Record.SightsOf(spell).AddKept(timeMs - since);
        unit.Channel = null;
    }

    /// <summary>Who does nothing for so long after its spawn does not begin with a channel.</summary>
    private const int IdleMs = 10_000;

    private static void EndPeace(Unit unit)
    {
        if (unit.Channel == null && unit.PeaceSince is { } idle && unit.LastSeen - idle >= IdleMs)
            unit.Record.SeenIdle.Add(unit.Guid);
        EndChannel(unit, unit.LastSeen);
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
            if (unit.TimesSinceSpawn != null && since == unit.SeenSince)
                unit.Record.SeenFromSpawn.Add(unit.LastSeen - since);
            unit.Record.LongestSight[unit.Guid] = Math.Max(unit.Record.LongestSight.GetValueOrDefault(unit.Guid), unit.LastSeen - since);
        }
    }

    /// <returns>null = it still belongs to the action before</returns>
    private static AmbientObservation? AddSeen(Unit unit, SniffEvent e, AmbientKey what)
    {
        bool again = unit.Last.TryGetValue(what, out var before);
        if (again && e.TimeMs - before < MinInterval)
            return null;
        unit.Last[what] = e.TimeMs;
        foreach (var (other, time) in unit.Last)
            if (other.Kind != what.Kind && e.TimeMs - time <= AmbientRecord.SameMoment)
                unit.Record.SameMoments[(other, what)] = unit.Record.SameMoments.GetValueOrDefault((other, what)) + 1;
        if (!unit.Record.Actions.TryGetValue(what, out var seen))
            seen = unit.Record.Actions[what] = new AmbientObservation();
        if (again)
            seen.AddPause(e.Guid!, (int)(e.TimeMs - before));
        else
        {
            seen.StartSeries(e.Guid!);
            if (unit.BeforeAway?.Remove(what, out var earlier) == true && e.TimeMs - earlier.TimeMs is var pause && pause >= earlier.AwayMs * PauseToAway)
                seen.AddPause(e.Guid!, (int)pause, false);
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
