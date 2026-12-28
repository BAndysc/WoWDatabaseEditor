using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Finds the fights of the creatures and what they do in them.</summary>
public sealed class CombatObserver
{
    /// <summary>In it a creature has no time for all of its spells.</summary>
    private const int ShortFightMs = 5000;
    /// <summary>A spell which another one casts starts with it.</summary>
    private const int FollowsMs = 100;
    private const int MinFollowing = 3;
    /// <summary>Two timers rarely end in the same update.</summary>
    private const int MinAtOnce = 2;
    /// <summary>In percent: the other spell can be out of sight.</summary>
    private const int MostlyFollows = 80;
    /// <summary>The same, when the names tell that it is a part of the other spell.</summary>
    private const int PartMostlyFollows = 60;
    private const int MinInPeace = 2;
    /// <summary>In percent: some scripts leave one point of health to who seems to die.</summary>
    private const float SeemsDeadPct = 0.1f;
    /// <summary>Different new spells of a creature which lives on without health, for so long, are a scene.</summary>
    private const int MinStepsWithoutHealth = 2, LongWithoutHealthMs = 5000;
    private const int MinFarewells = 2;
    /// <summary>Fewer casts can be the one of an aura which was not seen.</summary>
    private const int MinUnexplained = 3;
    private const int MinAtSpawn = 2;
    /// <summary>In percent of the spawns.</summary>
    private const int MostSpawns = 80;
    /// <summary>In percent of its duration: the aura of the last cast is there until then, the cast time can shorten the rest.</summary>
    private const int SurelyThere = 75;
    /// <summary>A cast which is due comes in this time, also when the creature does something else at first.</summary>
    private const int SurelyFreeMs = 4000;
    private const int ShownLines = 5;
    /// <summary>Every creature dazes a target it hits from behind.</summary>
    public const uint SpellDazed = 1604;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;

    public CombatObserver(ICachedDatabaseProvider database, IDbcSpellService spells)
    {
        this.database = database;
        this.spells = spells;
    }

    /// <summary>All creatures which fought, spoke or died.</summary>
    public IReadOnlyList<CombatRecord> Observe(IReadOnlyList<SniffEventCollector> sniffs, uint? onlyEntry, CancellationToken token)
    {
        var records = new Dictionary<uint, CombatRecord>();
        var talk = new CombatTalk();
        var deathSpells = DeathSpells.Find(sniffs.Select(sniff => sniff.Events), spells.IsSuicide, spells.IsForTheDead);
        foreach (var sniff in sniffs)
        {
            token.ThrowIfCancellationRequested();
            new FightRecorder(sniff, onlyEntry, deathSpells, talk, records, database, spells).Run();
            talk.EndOfSniff();
        }
        foreach (var record in records.Values)
        {
            token.ThrowIfCancellationRequested();
            Summarize(record, deathSpells, talk);
        }
        return records.Values.ToList();
    }

    private const int MinBeforeFights = 3;
    /// <summary>In percent of the casts: a new fight can come right after the last one.</summary>
    private const int MostBeforeFights = 75;

    private void Summarize(CombatRecord record, DeathSpells deathSpells, CombatTalk talk)
    {
        var cast = record.Fights.SelectMany(f => f.Casts).Select(c => c.Spell).ToHashSet();
        var triggered = cast.SelectMany(spells.TriggeredSpells).ToHashSet();
        record.FollowingSpells = FindFollowing(record.Fights);
        triggered.UnionWith(record.FollowingSpells.Keys);
        record.NoCombatSpells = cast.Where(spells.IsNoCombatSpell).ToList();
        cast.ExceptWith(triggered);
        var reactions = record.Hits.Find().ToList();
        record.EndlessChannels = cast.Where(s => spells.IsEndlessChannel(s) && (record.ChannelsInPeace.Contains(s) || record.Moments.GetValueOrDefault(s) is { InPeace: > 0 })).ToList();
        cast.ExceptWith(record.EndlessChannels);
        record.Reactions = reactions.Where(r => cast.Contains(r.Spell)).ToDictionary(r => r.Spell);
        cast.ExceptWith(record.Reactions.Keys);
        record.StepsOfReactions = record.Hits.StepsAfter(record.Reactions.Keys, cast);
        cast.ExceptWith(record.StepsOfReactions.Select(s => s.Spell));
        record.SpellsAfterSurrender = cast.Where(s => record.Moments.GetValueOrDefault(s) is { } moments && moments.AfterSurrender == moments.All).ToList();
        cast.ExceptWith(record.SpellsAfterSurrender);
        record.NoCombatSpells = record.NoCombatSpells.Except(record.SpellsAfterSurrender).ToList();
        record.Surrenders.RemoveAll(s => s.Faction is { } faction && record.FactionsOfFights.Contains(faction));
        record.SpawnFaction = FindSpawnFaction(record.FactionsAfterSpawn);
        record.SpellsOfAnyTime = cast.Where(s => record.Moments.GetValueOrDefault(s)?.InPeace is >= MinInPeace and var inPeace && inPeace >= record.PacketsOf(s).Count()).ToList();
        record.StepsOfAnyTime = record.SpellsOfAnyTime.Count == 0 ? []
            : record.Hits.StepsAfterSome(record.SpellsOfAnyTime, cast.Except(record.SpellsOfAnyTime).Where(s => record.Moments.GetValueOrDefault(s) is { InPeace: > 0 }));
        cast.ExceptWith(record.StepsOfAnyTime.Select(s => s.Spell));
        record.SpellsBeforeFights = cast.Where(spell => record.CastsOnBystanders.TryGet(spell, out var before) && record.PacketsOf(spell).All(before.Contains)
            && !record.SpellsOfAnyTime.Contains(spell)).ToList();
        cast.ExceptWith(record.SpellsBeforeFights);
        record.PreparingSpells = cast.Where(s => record.Moments.GetValueOrDefault(s) is { BeforeFight: >= MinBeforeFights } moments && Amounts.IsAtLeast(moments.BeforeFight, moments.All, MostBeforeFights)).ToList();
        cast.ExceptWith(record.PreparingSpells);
        record.Spawns = talk.SpawnsOf(record.Entry);
        record.SpawnSpells = FindSpawnSpells(record);
        cast.ExceptWith(record.SpawnSpells.Keys);
        cast.ExceptWith(record.SpellsOfAnyTime);
        cast.ExceptWith(record.NoCombatSpells);
        record.FarewellSpells = cast.Where(s => IsFarewell(record, s)).ToList();
        cast.ExceptWith(record.FarewellSpells);
        record.FeignedDeathSpells = FindFeignedDeath(record, cast);
        cast.ExceptWith(record.FeignedDeathSpells);
        record.ChangeSpells = cast.Where(s => record.Moments.GetValueOrDefault(s) is { WithChange: > 0 } moments && moments.WithChange == moments.All).ToList();
        cast.ExceptWith(record.ChangeSpells);
        record.StepSpells = FindSteps(record, cast);
        cast.ExceptWith(record.StepSpells);
        var travels = cast.Where(s => record.Moments.GetValueOrDefault(s) is { All: 1 } && spells.IsTravel(s)).ToList();
        record.NoCombatSpells = [.. record.NoCombatSpells, .. travels];
        cast.ExceptWith(travels);
        record.UnknownSpells = spells.SpellCount > 0 ? cast.Where(s => !spells.Exists(s)).ToList() : [];
        cast.ExceptWith(record.UnknownSpells);
        record.Spells = cast.ToDictionary(spell => spell, spell => Observe(record.Fights, spell));
        record.DeathSpells = deathSpells.Where(d => d.Entry == record.Entry && !(d.IsBeforeDeath && reactions.Any(r => r.Spell == d.Spell)) &&
            (d.Reason == DeathSpellReason.OfMany || !triggered.Contains(d.Spell) && (spells.SpellCount == 0 || spells.Exists(d.Spell))));
        var explained = record.AllCasts.Spells.Concat(record.Auras).SelectMany(spells.TriggeredSpells).ToHashSet();
        record.UnexplainedCasts = [.. record.TriggeredCasts.Spells.Where(s => record.TriggeredCasts.Of(s)!.Count >= MinUnexplained && spells.Exists(s) &&
            s != SpellDazed && !explained.Contains(s) && !record.AllCasts.Contains(s) && !record.Causes.ContainsKey(s) && !record.AllCasts.Spells.Any(own => spells.IsPartOf(s, own)))];
        var notes = new List<string>();
        FindLines(record, talk, notes);
        AddNotes(record, notes);
        record.LineNotes = notes;
    }

    private const int MinSpawnFactions = 2;

    private static SpawnFaction? FindSpawnFaction(List<FactionAfterSpawn> changes) =>
        changes.Count >= MinSpawnFactions && changes.All(c => c.Faction == changes[0].Faction) && TimeRange.Of(changes.Select(c => c.AfterMs).ToList()) is { } after
            ? new SpawnFaction(changes[0].Faction, after, changes.Count, changes[0].Packet, changes[0].Guid) : null;

    private static void FindLines(CombatRecord record, CombatTalk talk, List<string> notes)
    {
        record.Lines = talk.LinesOf(record.Entry, notes);
        record.SaidAt = talk.SaidAt(record.Entry);
        record.SpellLines = SpellLines.Find(record.Entry, record.Fights, record.Spells.Keys.ToList(), record.Lines.SelectMany(l => l.Line.Texts).ToHashSet());
        var chatter = FightChatter.Find(record.Entry, record.Fights, record.Lines.SelectMany(l => l.Line.Texts)
            .Concat(record.SpellLines.OfSpells.SelectMany(l => l).SelectMany(line => line.Texts)).ToHashSet());
        if (chatter?.Timer is { } timer)
        {
            record.Lines = [.. record.Lines, chatter];
            record.SpellLines = record.SpellLines with { Others = [] };
            notes.Add($"Speaks in fights every {TimeRange.Of(timer.Pauses)} ({timer.Pauses.Count} pauses), " +
                $"so rather a timer with a random line than its health: {string.Join(", ", chatter.Line.Texts.Select(text => $"'{text}'"))}");
        }
    }

    /// <summary>What the casts and the lines in fights are, when they are no timers.</summary>
    private void AddNotes(CombatRecord record, List<string> notes)
    {
        foreach (var lines in record.SpellLines.OfSpells)
            notes.Add($"Says {string.Join(" and ", lines.Select(line => string.Join(" or ", line.Texts.Select(t => $"'{t}'"))))} when it casts {spells.Named(lines.Key)}");
        if (record.SpellLines is { Before: { } before, Others: var waiting })
            notes.Add($"Says always {before.After} after it begins to cast {spells.Named(before.Spell)} ({before.Count} times): {string.Join(", ", waiting.Take(ShownLines).Select(l => $"'{l.Text}'"))}. " +
                "The event of the cast has to wait and then say one of them");
        else if (record.SpellLines.Others.Count > 0)
            notes.Add($"Says in the middle of fights, nothing tells for sure why: {string.Join(", ", record.SpellLines.Others.Take(ShownLines))}. " +
                "See sniff_events: health, a timer, an answer to another creature?");
        foreach (var spell in record.FarewellSpells)
            notes.Add($"{spells.Named(spell)} is cast only {(IsAtExit(record, spell) ? "in the moment in which it stops to fight" : "right before it despawns or dies")} " +
                $"(packet {record.PacketsOf(spell).First()}): it belongs to what makes the creature leave, and not to the fight");
        if (record.StepSpells.Count > 0)
            notes.Add($"{string.Join(" and ", record.StepSpells.Select(s => spells.Named(s)))}: cast once, in the same moment as each other (packet {record.PacketsOf(record.StepSpells[0]).First()}). " +
                "Rather a step of a scene in the fight than timers, so they are not drafted: see with sniff_events what comes before them");
        if (record.UnexplainedCasts.Count > 0)
            notes.Add($"Not in the draft, marked as cast by something else, and nothing which was seen does it: {string.Join(", ", record.UnexplainedCasts.Select(s =>
                $"{spells.Named(s)} {record.TriggeredCasts.Of(s)!.Count} times, first in packet {record.TriggeredCasts.Of(s)![0]}"))}. An effect which only the server knows, or a script casts it as triggered");
        foreach (var ofSpell in record.Fights.SelectMany(f => f.Breaks).GroupBy(b => b.Spell))
            notes.Add($"It does not attack while it has {spells.Named(ofSpell.Key)} ({ofSpell.Count()} times, for {TimeRange.Of([.. ofSpell.Select(b => (int)b.LengthMs)])}): " +
                "a phase or a scene of the fight. The timers of the draft leave that time out, but nothing in the draft stops the attacks then");
        foreach (var spell in record.ChangeSpells)
            notes.Add($"{spells.Named(spell)}: cast only in the moment in which a script gives it another faction, or its passenger leaves (packet {record.PacketsOf(spell).First()}): a step of a scene and no timer, so it is not drafted");
        if (record.FeignedDeathSpells.Count > 0)
            notes.Add($"It seems to die, and casts without health {string.Join(", ", record.FeignedDeathSpells.Select(s => spells.Named(s)))} (packet {record.PacketsOf(record.FeignedDeathSpells[0]).First()}): " +
                "the steps of a scene, which begins when its health would be 0. They are not drafted: sniff_scene_draft from that packet on drafts them. " +
                "Something has to keep it alive until then, and its other spells have to stop");
        foreach (var reaction in record.Reactions.Values)
            notes.Add($"{spells.Named(reaction.Spell)} always comes {reaction.Describe(spells.Named(reaction.To))} ({reaction.Count} times, " +
                $"packet {record.AllCasts.Of(reaction.Spell)?[0]}): an event of that hit casts it, and not a timer of the fight");
        if (record.UnclearLines > 0)
            notes.Add($"Says {record.UnclearLines} lines in a language which the player does not speak (first in packet {record.FirstUnclearLine}): the client got random words, so the texts are not in the draft");
        foreach (var step in record.StepsOfReactions)
            notes.Add($"{spells.Named(step.Spell)} always comes {step.After} after it casts {spells.Named(step.First)} ({step.Count} times): the next step of that answer, and not a timer of the fight");
        foreach (var step in record.StepsOfAnyTime)
            notes.Add($"Left out: {spells.Named(step.Spell)}. It always comes {step.After} after {spells.Named(step.First)} ({step.Count} times, also outside of fights): the next step of that, and not a timer of the fight");
        if (record.CastWhileControlled.Spells.ToList() is { Count: > 0 } controlled)
            notes.Add($"Cast on its own while a player controls it: {string.Join(", ", controlled.Select(s => spells.Named(s)))} (packet {controlled.Min(s => record.CastWhileControlled.Of(s)![0])}). " +
                "More likely the steps of a scene than timers of a fight, see sniff_events. In SmartAI only events with the flag 'while charmed' occur then");
        if (record.SpellsAfterSurrender.Count > 0)
            notes.Add($"{string.Join(", ", record.SpellsAfterSurrender.Select(s => spells.Named(s)))}: cast only after it gives up (packet {record.AllCasts.Of(record.SpellsAfterSurrender[0])![0]}), so a step of that scene");
        if (record.SpawnFaction is { } becomes)
            notes.Add($"Takes the faction {becomes.Faction} {becomes.After} after its spawn ({becomes.Count} times, packet {becomes.Packet}), which the draft does not do: without it the creature can be friendly and never fight. " +
                $"An event of the spawn has to do it, sniff_scene_draft with the actor {becomes.Guid} drafts it");
        if (record.Enablers.Describe(record.SpawnFaction?.Faction) is { } enabled)
            notes.Add(enabled);
        foreach (var (spell, times, packet) in record.AurasUntilFight.Find())
            notes.Add($"{spells.Named(spell)} is on it until its fight begins ({times} times, first in packet {packet}), which the draft does not do: " +
                "an event of the aggro has to remove it, and one of the reset gives it back, unless the aura ends in fights on its own");
        foreach (var spell in record.SpellsBeforeFights)
            notes.Add($"{spells.Named(spell)} is cast right before a fight begins on somebody it was not seen fighting with ({string.Join(", ", record.TargetEntries.GetValueOrDefault(spell) ?? [])}, packet {record.CastsOnBystanders.Of(spell)![0]}): " +
                "a step of a scene or an answer to that creature, so it is not drafted");
        foreach (var spell in record.PreparingSpells)
            notes.Add($"{spells.Named(spell)} is cast on itself some time before a fight begins ({record.Moments[spell].BeforeFight} of {record.Moments[spell].All} times, packet {record.PacketsOf(spell).First()}): " +
                "what starts the fight makes it cast, e.g. an option of its gossip. It is not drafted: see sniff_events");
        foreach (var death in record.DeathSpells.Because(DeathSpellReason.EndOfSpell))
            notes.Add($"{spells.Named(death.Spell)} comes with the death only when the creature cast {spells.Named(death.EndOf!.Value)} before (packet {death.Packets[0]}): " +
                "the end of that spell casts it, and no event of the death");
        foreach (var death in record.DeathSpells.Because(DeathSpellReason.NeedsAura))
            notes.Add($"{spells.Named(death.Spell)} comes with the death only when the creature has the aura {spells.Named(death.Aura!.Value)} ({death.Deaths} deaths, packet {death.Packets[0]}): " +
                "an event of the death alone would cast it too often, so it is not drafted. A script which knows of the aura is needed");
        notes.AddRange(FightEmotes.Describe(record.Fights, spells));
        foreach (var death in record.DeathSpells.Because(DeathSpellReason.Unclear))
            notes.Add($"{spells.Named(death.Spell)} was cast only in the moment of a death (packet {death.Packets[0]}), " +
                "too few times to tell if the death makes it: it is not drafted");
    }

    private Dictionary<uint, SpawnSpell> FindSpawnSpells(CombatRecord record)
    {
        var ofOthers = record.Moments.Keys.SelectMany(spells.TriggeredSpells).ToHashSet();
        var result = new Dictionary<uint, SpawnSpell>();
        foreach (var (spell, moments) in record.Moments)
            if (moments.AtSpawn == moments.All && moments.AtSpawn is > 0 and var times && (times >= MinAtSpawn || moments.OnSelf == times)
                && !ofOthers.Contains(spell) && !record.EndlessChannels.Contains(spell) && !(record.TriggeredCasts.Of(spell)?.Count > moments.All) && (spells.SpellCount == 0 || spells.Exists(spell)))
                result[spell] = new SpawnSpell(spell, times, KindOf(spell, moments));
        return result;

        SpawnSpellKind KindOf(uint spell, CastMoments moments) =>
            moments.AtSpawn < MinAtSpawn || moments.OnSelf != moments.AtSpawn || !Amounts.IsAtLeast(moments.AtSpawn, record.Spawns, MostSpawns) || spells.BuffDurationOf(spell) != null ? SpawnSpellKind.Unclear
            : spells.IsEndlessAura(spell) ? SpawnSpellKind.Aura : SpawnSpellKind.Script;
    }

    private static bool IsAtExit(CombatRecord record, uint spell) => record.Moments.GetValueOrDefault(spell) is { AtExit: > 0 } moments && moments.AtExit == moments.All;

    /// <summary>A boss which seems to die casts them together, or one after another until it gets up: no timers, nor events of its health of their own.</summary>
    private List<uint> FindFeignedDeath(CombatRecord record, IReadOnlySet<uint> cast)
    {
        var result = new HashSet<uint>();
        var withHealth = record.Fights.SelectMany(f => f.Casts).Where(c => !IsWithoutHealth(c)).Select(c => c.Spell).ToHashSet();
        foreach (var fight in record.Fights)
        {
            var steps = fight.Casts.Where(c => IsWithoutHealth(c) && cast.Contains(c.Spell) && !withHealth.Contains(c.Spell)).ToList();
            if (fight.Casts.Exists(c => IsWithoutHealth(c) && c.OnSelf && spells.CanBeFeignDeath(c.Spell)) || IsScene(steps))
                result.UnionWith(steps.Select(c => c.Spell));
        }
        return [.. result];

        // (who only can't die goes on with the spells which it cast before)
        static bool IsScene(List<FightCast> steps) => steps.DistinctBy(c => c.Spell).Count() >= MinStepsWithoutHealth && steps[^1].TimeMs - steps[0].TimeMs >= LongWithoutHealthMs;

        static bool IsWithoutHealth(FightCast cast) => cast.HealthPct < SeemsDeadPct;
    }

    /// <summary>Different spells which were cast once, all at the same time: several timers would rarely end together. An event of the aggro or of low health can do it.</summary>
    private List<uint> FindSteps(CombatRecord record, IReadOnlySet<uint> cast)
    {
        var result = new List<uint>();
        foreach (var fight in record.Fights)
        {
            var once = fight.Casts.Where(c => cast.Contains(c.Spell) && record.Moments.GetValueOrDefault(c.Spell) is { All: 1 } && !(c.HealthPct <= CombatPlanner.NearDeathPct) &&
                                              c.TimeMs - (fight.StartMs ?? fight.SeenFromMs) > FightRecorder.OpeningMs).ToList();
            for (int i = 0; i < once.Count; ++i)
                if (i > 0 && AreTogether(once[i - 1], once[i]) || i + 1 < once.Count && AreTogether(once[i], once[i + 1]))
                    result.Add(once[i].Spell);
        }
        return result;

        // (the parts of one ability have one name, a timer can cast them all)
        bool AreTogether(FightCast first, FightCast second) => second.TimeMs - first.TimeMs <= FightRecorder.SameUpdateMs &&
                                                               (spells.SpellCount == 0 || spells.GetName(first.Spell) != spells.GetName(second.Spell));
    }

    private static bool IsFarewell(CombatRecord record, uint spell)
    {
        if (IsAtExit(record, spell))
            return true;
        if (record.Moments.GetValueOrDefault(spell) is { AtEnd: >= MinFarewells } moments && moments.AtEnd == moments.All)
            return true;
        int casts = 0;
        foreach (var fight in record.Fights)
            foreach (var cast in fight.Casts)
                if (cast.Spell != spell)
                    continue;
                else if (fight.EndsWithDespawn && fight.EndMs - cast.TimeMs <= FightRecorder.FarewellMs)
                    casts++;
                else
                    return false;
        return casts >= MinFarewells;
    }

    private Dictionary<uint, uint> FindFollowing(IReadOnlyList<Fight> fights)
    {
        var count = new Dictionary<uint, int>();
        var after = new Dictionary<(uint Spell, uint First), int>();
        // in the same update of the creature, and not at the beginning of the fight: an event of the aggro can cast both
        var atOnce = new Dictionary<(uint Spell, uint First), int>();
        var begun = new HashSet<uint>();
        foreach (var fight in fights)
        {
            var casts = fight.Casts;
            for (int i = 0; i < casts.Count; ++i)
            {
                var cast = casts[i];
                count[cast.Spell] = count.GetValueOrDefault(cast.Spell) + 1;
                if (cast is { HasStart: true, HasBar: false })
                    begun.Add(cast.Spell);
                for (int j = i - 1; j >= 0 && cast.TimeMs - casts[j].TimeMs <= FollowsMs; --j)
                {
                    var pair = (cast.Spell, casts[j].Spell);
                    after[pair] = after.GetValueOrDefault(pair) + 1;
                    if (cast.TimeMs - casts[j].TimeMs <= FightRecorder.SameUpdateMs && casts[j].Spell != cast.Spell && cast.TimeMs - (fight.StartMs ?? fight.SeenFromMs) > FightRecorder.OpeningMs)
                        atOnce[pair] = atOnce.GetValueOrDefault(pair) + 1;
                }
            }
        }
        var result = new Dictionary<uint, uint>();
        foreach (var ((spell, first), times) in after.OrderByDescending(a => a.Value))
            if ((times >= MinFollowing && Amounts.IsAtLeast(times, count[spell], MostlyFollows) || times == count[spell] && spells.IsPartOf(spell, first) ||
                    times >= MinFollowing && Amounts.IsAtLeast(times, count[spell], PartMostlyFollows) && spells.IsPartOf(spell, first)) && !result.ContainsKey(first))
                AddPair(spell, first);
        foreach (var ((spell, first), times) in atOnce)
            if (times >= MinAtOnce && times == count[spell] && !result.ContainsKey(first))
                AddPair(spell, first);
        AddWithoutStart(fights, result);
        return result;

        // the client is never told that a spell begins which another one casts, no matter which one comes first.
        // When it is told of both, an event of the creature casts both
        void AddPair(uint spell, uint first)
        {
            if (!begun.Contains(spell))
                result.TryAdd(spell, first);
            else if (!begun.Contains(first) && Amounts.IsAtLeast(after[(spell, first)], count[first], MostlyFollows))
                result.TryAdd(first, spell);
        }
    }

    /// <summary>Never told to begin, and always in the moment in which another cast begins: that spell casts it, no matter
    /// which of them comes first. Once is enough to know it. (With a cast bar it casts nothing when it begins.)</summary>
    private static void AddWithoutStart(IReadOnlyList<Fight> fights, Dictionary<uint, uint> following)
    {
        var parents = new Dictionary<uint, uint>();
        var others = new HashSet<uint>();
        foreach (var casts in fights.Select(f => f.Casts))
            for (int i = 0; i < casts.Count; ++i)
                if (others.Contains(casts[i].Spell))
                    continue;
                else if (!casts[i].HasStart && FindStarted(casts, i) is { } parent && parents.GetValueOrDefault(casts[i].Spell, parent) == parent)
                    parents[casts[i].Spell] = parent;
                else
                    others.Add(casts[i].Spell);
        foreach (var (spell, parent) in parents)
            if (!others.Contains(spell) && !following.ContainsKey(parent))
                following.TryAdd(spell, parent);
    }

    /// <returns>the spell which begins in the moment of the cast</returns>
    private static uint? FindStarted(List<FightCast> casts, int index)
    {
        var time = casts[index].TimeMs;
        for (int i = index - 1; i >= 0 && time - casts[i].TimeMs <= FollowsMs; --i)
            if (casts[i] is { HasStart: true, HasBar: false })
                return casts[i].Spell;
        for (int i = index + 1; i < casts.Count && casts[i].TimeMs - time <= FollowsMs; ++i)
            if (casts[i] is { HasStart: true, HasBar: false })
                return casts[i].Spell;
        return null;
    }

    private CombatObservation Observe(IReadOnlyList<Fight> fights, uint spell)
    {
        var seen = Observe(fights, spell, null);
        if (seen.HasSides)
            seen.Sides = new HealSides(Observe(fights, spell, true), Observe(fights, spell, false));
        return seen;
    }

    /// <param name="fights">of the creatures of one entry</param>
    /// <param name="spell">which they cast</param>
    /// <param name="onSelf">only the casts on itself or only the others, null = all</param>
    private CombatObservation Observe(IReadOnlyList<Fight> fights, uint spell, bool? onSelf)
    {
        var seen = new CombatObservation
        {
            Spell = spell, IsHeal = spells.IsHeal(spell), IsForFriends = spells.IsForFriends(spell), IsAroundCaster = spells.IsAroundCaster(spell),
            IsShot = spells.IsShot(spell), IsRangedAttack = spells.IsRangedAttack(spell), Range = spells.GetSpellRange(spell),
            IsEndlessAura = spells.IsEndlessAura(spell), IsBuffAround = spells.IsBuffAround(spell),
            DurationMs = spells.GetSpellDuration(spell) is { TotalMilliseconds: > 0 and < int.MaxValue } duration ? (int)duration.TotalMilliseconds : 0
        };
        var lastOn = new Dictionary<string, long>();
        foreach (var fight in fights)
        {
            long? last = null;
            lastOn.Clear();
            foreach (var cast in fight.Casts)
            {
                if (cast.Spell != spell || onSelf is { } wanted && cast.OnSelf != wanted)
                    continue;
                if (cast.Target != null)
                {
                    if (lastOn.TryGetValue(cast.Target, out var on) && !Amounts.IsAtLeast(cast.TimeMs - on, seen.DurationMs, SurelyThere))
                        seen.OverOwnAura++;
                    if (!cast.HitNobody)
                        lastOn[cast.Target] = cast.TimeMs;
                }
                if (last is { } before)
                {
                    // (the timers can begin again after a break)
                    if (fight.ActiveMs(before, cast.TimeMs) == cast.TimeMs - before)
                        seen.Repeat.Add((int)(cast.TimeMs - before));
                }
                else
                {
                    if (fight.StartMs is { } start)
                        seen.AddFirst((int)fight.ActiveMs(start, cast.TimeMs), (int)fight.ActiveMs(fight.Reactions.Where(reacted => reacted <= cast.TimeMs).Append(start).Max(), cast.TimeMs));
                    // it goes down only, so the last one is the lowest
                    if (fight.Health.FindLastIndex(h => cast.TimeMs - h.TimeMs >= SurelyFreeMs) is >= 0 and var known)
                        seen.HealthBefore.Add(fight.Health[known].Pct);
                }
                last = cast.TimeMs;
                seen.Add(cast);
            }
            if (last is { } end)
            {
                seen.LatestMs = Math.Max(seen.LatestMs, (int)(end - fight.SeenFromMs));
                seen.LongestWithout = Math.Max(seen.LongestWithout, (int)fight.ActiveMs(end, fight.EndMs));
                seen.FightsWith++;
                if (fight.StartMs != null)
                    seen.WholeFightsWith++;
            }
            else if (fight.EndMs - fight.SeenFromMs >= ShortFightMs)
            {
                seen.FightsWithout++;
                seen.WithoutMs.Add((int)(fight.EndMs - fight.SeenFromMs));
                if (fight.StartMs != null)
                    seen.WholeWithoutMs.Add((int)(fight.EndMs - fight.SeenFromMs));
            }
        }
        return seen;
    }
}
