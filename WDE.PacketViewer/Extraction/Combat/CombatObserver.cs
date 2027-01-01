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
        var lines = new HitLineFinder(sniffs);
        var signals = new CommonSignals(sniffs.Select(sniff => sniff.Events));
        foreach (var record in records.Values)
        {
            token.ThrowIfCancellationRequested();
            record.LinesOfHits = lines.Find(record.Entry);
            Summarize(record, deathSpells, talk, signals);
        }
        return records.Values.ToList();
    }

    private const int MinBeforeFights = 3;
    /// <summary>In percent of the casts: a new fight can come right after the last one.</summary>
    private const int MostBeforeFights = 75;

    private void Summarize(CombatRecord record, DeathSpells deathSpells, CombatTalk talk, CommonSignals signals)
    {
        var cast = record.Fights.SelectMany(f => f.Casts).Select(c => c.Spell).ToHashSet();
        var triggered = cast.SelectMany(spells.TriggeredSpells).ToHashSet();
        record.KeptAuras = TakeOut(cast, s => IsKeptAura(record, s));
        record.FollowingSpells = FindFollowing(record.Fights, record.KeptAuras).Where(pair => !IsOwnSpawnSpell(record, pair.Key, pair.Value)).ToDictionary();
        triggered.UnionWith(record.FollowingSpells.Keys);
        record.NoCombatSpells = cast.Where(spells.IsNoCombatSpell).ToList();
        cast.ExceptWith(triggered);
        record.Ticks = ChannelTicks.Find(record.Fights, cast, record.AllCasts.Spells.ToList(), spells);
        cast.ExceptWith(record.Ticks.Select(t => t.Spell));
        var reactions = record.Hits.Find().ToList();
        record.EndlessChannels = TakeOut(cast, s => spells.IsEndlessChannel(s) && (record.ChannelsInPeace.Contains(s) || record.Moments.GetValueOrDefault(s) is { InPeace: > 0 }));
        record.Reactions = reactions.Where(r => cast.Contains(r.Spell) || deathSpells.Any(d => d.Entry == record.Entry && d.Spell == r.Spell && IsOfHit(d))).ToDictionary(r => r.Spell);
        cast.ExceptWith(record.Reactions.Keys);
        record.StepsOfReactions = record.Hits.StepsAfter(reactions.Select(r => r.Spell), cast);
        cast.ExceptWith(record.StepsOfReactions.Select(s => s.Spell));
        record.SpellsAfterSurrender = TakeOut(cast, s => record.Moments.GetValueOrDefault(s) is { } moments && moments.AfterSurrender == moments.All);
        record.NoCombatSpells = record.NoCombatSpells.Except(record.SpellsAfterSurrender).ToList();
        record.Surrenders.RemoveAll(s => s.Faction is { } faction && record.FactionsOfFights.Contains(faction));
        record.SpawnFaction = FindSpawnFaction(record.FactionsAfterSpawn);
        record.SpellsOfAnyTime = cast.Where(s => record.Moments.GetValueOrDefault(s)?.InPeace is >= MinInPeace and var inPeace && inPeace >= record.PacketsOf(s).Count()).ToList();
        record.StepsOfAnyTime = record.SpellsOfAnyTime.Count == 0 ? []
            : record.Hits.StepsAfterSome(record.SpellsOfAnyTime, cast.Except(record.SpellsOfAnyTime).Where(s => record.Moments.GetValueOrDefault(s) is { InPeace: > 0 }));
        cast.ExceptWith(record.StepsOfAnyTime.Select(s => s.Spell));
        record.SpellsAfterLines = TakeOut(cast, s => record.Moments.GetValueOrDefault(s)?.IsAfterLine == true);
        record.SpellsBeforeFights = TakeOut(cast, spell => record.CastsOnBystanders.TryGet(spell, out var before) && record.PacketsOf(spell).All(before.Contains)
            && !record.SpellsOfAnyTime.Contains(spell));
        record.CommonSpells = TakeOut(cast, s => signals.IsSignal(record.Entry, s));
        record.SpellsBetweenFights = TakeOut(cast, s => record.Moments.GetValueOrDefault(s) is { } moments && IsBetweenFights(moments));
        record.PreparingSpells = TakeOut(cast, s => record.Moments.GetValueOrDefault(s) is { BeforeFight: >= MinBeforeFights } moments && Amounts.IsAtLeast(moments.BeforeFight, moments.All, MostBeforeFights));
        record.Spawns = talk.SpawnsOf(record.Entry);
        record.SpawnSpells = FindSpawnSpells(record);
        cast.ExceptWith(record.SpawnSpells.Keys);
        cast.ExceptWith(record.SpellsOfAnyTime);
        cast.ExceptWith(record.NoCombatSpells);
        record.FarewellSpells = TakeOut(cast, s => IsFarewell(record, s));
        record.FeignedDeathSpells = FindFeignedDeath(record, cast);
        cast.ExceptWith(record.FeignedDeathSpells);
        record.SpellsWithFeignedDeath = TakeOut(cast, s => IsWithFeignedDeath(record.Fights, s));
        if (record.SpellsWithFeignedDeath.Count > 0)
            record.SpellsWithFeignedDeath = [.. record.SpellsWithFeignedDeath, .. TakeOut(cast, spells.IsEndlessFeignDeath)];
        record.ChangeSpells = TakeOut(cast, s => record.Moments.GetValueOrDefault(s) is { WithChange: > 0 } moments && moments.WithChange == moments.All);
        record.StepSpells = FindSteps(record, cast);
        cast.ExceptWith(record.StepSpells);
        record.SpellsAfterDeaths = SpellsAfterDeaths.Find(record.Fights, cast);
        cast.ExceptWith(record.SpellsAfterDeaths);
        record.StepsOfFights = FightSteps.Find(record.Fights, cast);
        cast.ExceptWith(record.StepsOfFights.Select(s => s.Spell));
        var travels = TakeOut(cast, s => record.Moments.GetValueOrDefault(s) is { All: 1 } && spells.IsTravel(s));
        record.NoCombatSpells = [.. record.NoCombatSpells, .. travels];
        record.UnknownSpells = spells.SpellCount > 0 ? TakeOut(cast, s => !spells.Exists(s)) : [];
        record.Spells = cast.ToDictionary(spell => spell, spell => Observe(record.Fights, spell));
        var explained = record.AllCasts.Spells.Concat(record.Auras).SelectMany(spells.TriggeredSpells).ToHashSet();
        record.DeathSpells = deathSpells.Where(d => d.Entry == record.Entry && !IsOfHit(d) && !(d.IsAlwaysTriggered && IsOfPlayerClass(d.Spell)) &&
            (d.Reason == DeathSpellReason.OfMany || !triggered.Contains(d.Spell) && !(explained.Contains(d.Spell) && record.TriggeredCasts.Contains(d.Spell)) && (spells.SpellCount == 0 || spells.Exists(d.Spell))));
        record.UnexplainedCasts = [.. record.TriggeredCasts.Spells.Where(s => record.TriggeredCasts.Of(s)!.Count >= MinUnexplained && spells.Exists(s) &&
            s != SpellDazed && !IsOfPlayerClass(s) && !explained.Contains(s) && !record.AllCasts.Contains(s) && !record.Causes.ContainsKey(s) && !record.AllCasts.Spells.Any(own => spells.IsPartOf(s, own)))];
        // (e.g. the souls which come out of who a demon hunter kills)
        bool IsOfPlayerClass(uint spell) => spells.GetSpellFamily(spell).IsOfClass();
        // (what makes it cast can kill it, too: the ones which died without that did not cast)
        bool IsOfHit(DeathSpell d) => reactions.Any(r => r.Spell == d.Spell && (d.IsBeforeDeath || r.Source == HitSource.Creature && d.Deaths < record.Deaths));
        var notes = new List<string>();
        FindLines(record, talk, notes);
        notes.AddRange(new CombatNotes(record, spells).Write());
        record.LineNotes = notes;
    }

    private const int MinBetweenFights = 3;
    /// <summary>In percent of the casts: with fewer ones at the beginning or the end of a fight it has nothing to do with fights.</summary>
    private const int FewestAtFights = 10;

    /// <summary>One which comes only at the end of fights is of something else.</summary>
    private static bool IsBetweenFights(CastMoments moments) =>
        moments.AtEnter > 0 && Amounts.IsAtLeast(moments.AtEnter + moments.AtExit, moments.All, FewestAtFights) && moments.AtEnter + moments.AtExit + moments.InPeace is >= MinBetweenFights and var between && Amounts.IsAtLeast(between, moments.All, MostBeforeFights);

    /// <summary>What a spell is, only the first reason counts: the others do not see it any more.</summary>
    private static List<uint> TakeOut(HashSet<uint> cast, Func<uint, bool> isMeant)
    {
        var taken = cast.Where(isMeant).ToList();
        cast.ExceptWith(taken);
        return taken;
    }

    private const int MinKeptAuras = 3;

    private bool IsKeptAura(CombatRecord record, uint spell) =>
        spells.IsEndlessAura(spell) && !spells.IsEndlessChannel(spell) && record.Moments.GetValueOrDefault(spell) is { } moments && moments.OnSelf == moments.All &&
        record.AurasInPeace.Of(spell) is { Count: >= MinKeptAuras } sights && sights.Count >= moments.All &&
        record.Fights.All(f => f.Casts.Count(c => c.Spell == spell) <= 1);

    private const int MinSpawnFactions = 2;

    private static SpawnFaction? FindSpawnFaction(List<FactionAfterSpawn> changes) =>
        changes.Count >= MinSpawnFactions && changes.All(c => c.Faction == changes[0].Faction) && TimeRange.Of(changes.Select(c => c.AfterMs).ToList()) is { } after
            ? new SpawnFaction(changes[0].Faction, after, changes.Count, changes[0].Packet, changes[0].Guid) : null;

    private static void FindLines(CombatRecord record, CombatTalk talk, List<string> notes)
    {
        // (a spell makes it attack and speak: in all other fights it is silent)
        var ofSpells = record.LinesOfHits is { StartsFight: true } answers ? SpellLines.FindNearDeath(record.Fights).Concat(answers.Line.Texts).ToHashSet() : SpellLines.FindNearDeath(record.Fights);
        record.Lines = talk.LinesOf(record.Entry, notes, ofSpells);
        record.SaidAt = talk.SaidAt(record.Entry);
        var explained = record.Lines.SelectMany(l => l.Line.Texts).Concat(record.LinesOfHits?.Line.Texts ?? []).ToHashSet();
        record.SpellLines = SpellLines.Find(record.Entry, record.Fights, record.Spells.Keys.ToList(), explained);
        var chatter = FightChatter.Find(record.Entry, record.Fights, explained
            .Concat(record.SpellLines.OfSpells.SelectMany(l => l).SelectMany(line => line.Texts)).ToHashSet());
        if (chatter?.Timer is { } timer)
        {
            record.Lines = [.. record.Lines, chatter];
            record.SpellLines = record.SpellLines with { Others = [] };
            notes.Add($"Speaks in fights every {TimeRange.Of(timer.Pauses)} ({timer.Pauses.Count} pauses), " +
                $"so rather a timer with a random line than its health: {string.Join(", ", chatter.Line.Texts.Select(text => $"'{text}'"))}");
        }
    }

    /// <summary>At the spawn everything comes at once. A spell which can cast nothing did not cast what came after it.</summary>
    private bool IsOwnSpawnSpell(CombatRecord record, uint spell, uint first) =>
        record.Moments.GetValueOrDefault(spell) is { AtSpawn: > 0 } moments && moments.AtSpawn == moments.All && spells.CastsNothing(first) && !spells.IsPartOf(spell, first);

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

    internal static bool IsAtExit(CombatRecord record, uint spell) => record.Moments.GetValueOrDefault(spell) is { AtExit: > 0 } moments && moments.AtExit == moments.All;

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

    private bool IsWithFeignedDeath(IReadOnlyList<Fight> fights, uint spell)
    {
        var isCast = false;
        foreach (var fight in fights)
            foreach (var cast in fight.Casts)
                if (cast.Spell == spell)
                {
                    if (!fight.Casts.Exists(c => c.Spell != spell && c.OnSelf && Math.Abs(c.TimeMs - cast.TimeMs) <= FightRecorder.SameUpdateMs && spells.IsEndlessFeignDeath(c.Spell)))
                        return false;
                    isCast = true;
                }
        return isCast;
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

    private Dictionary<uint, uint> FindFollowing(IReadOnlyList<Fight> fights, IReadOnlyCollection<uint> leftOut)
    {
        var count = new Dictionary<uint, int>();
        var after = new Dictionary<(uint Spell, uint First), int>();
        // in the same update of the creature, and not at the beginning of the fight: an event of the aggro can cast both
        var atOnce = new Dictionary<(uint Spell, uint First), int>();
        var begun = new HashSet<uint>();
        foreach (var fight in fights)
        {
            var casts = leftOut.Count == 0 ? fight.Casts : fight.Casts.Where(c => !leftOut.Contains(c.Spell)).ToList();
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
            Spell = spell, IsHeal = spells.IsHeal(spell), IsSuicide = spells.IsSuicide(spell), IsForFriends = spells.IsForFriends(spell), NeedsEnemy = spells.NeedsEnemy(spell), IsAroundCaster = spells.IsAroundCaster(spell),
            IsShot = spells.IsShot(spell), IsRangedAttack = spells.IsRangedAttack(spell), Range = spells.GetSpellRange(spell),
            IsEndlessAura = spells.IsEndlessAura(spell), IsBuffAround = spells.IsBuffAround(spell),
            DurationMs = spells.GetSpellDuration(spell) is { TotalMilliseconds: > 0 and < int.MaxValue } duration ? (int)duration.TotalMilliseconds : 0
        };
        var unsurePauses = new List<int>();
        foreach (var fight in fights)
            AddCasts(seen, fight, onSelf, unsurePauses);
        seen.ResolveLateReactions();
        // (better than to know nothing)
        if (seen.Repeat.Count == 0)
            seen.Repeat.AddRange(unsurePauses);
        return seen;
    }

    /// <param name="seen">gets the casts of its spell</param>
    /// <param name="fight">with all casts</param>
    /// <param name="onSelf">only the casts on itself or only the others, null = all</param>
    /// <param name="unsurePauses">gets the ones in which the fight ended and began again</param>
    private static void AddCasts(CombatObservation seen, Fight fight, bool? onSelf, List<int> unsurePauses)
    {
        var lastOn = new Dictionary<string, long>();
        long? last = null;
        foreach (var cast in fight.Casts)
        {
            if (cast.Spell != seen.Spell || onSelf is { } wanted && cast.OnSelf != wanted)
                continue;
            if (cast.Target != null)
            {
                if (lastOn.TryGetValue(cast.Target, out var on) && !Amounts.IsAtLeast(cast.TimeMs - on, seen.DurationMs, SurelyThere))
                    seen.OverOwnAura++;
                if (!cast.HitNobody)
                    lastOn[cast.Target] = cast.TimeMs;
            }
            if (last is not { } before)
                AddFirstCast(seen, fight, cast);
            // (the timers can begin again after a break)
            else if (fight.ActiveMs(before, cast.TimeMs) == cast.TimeMs - before)
                (fight.IsInterrupted(before, cast.TimeMs) ? unsurePauses : seen.Repeat).Add((int)(cast.TimeMs - before));
            last = cast.TimeMs;
            seen.Add(cast);
        }
        if (last is { } end)
        {
            seen.LatestMs = Math.Max(seen.LatestMs, (int)(end - fight.SeenFromMs));
            seen.LongestWithout = Math.Max(seen.LongestWithout, (int)fight.ActiveMs(end, fight.EndMs));
            seen.LongestWhileCasting = Math.Max(seen.LongestWhileCasting, (int)fight.ActiveMs(end, Math.Max(end, fight.CastsUntilMs)));
            seen.FightsWith++;
            if (fight.StartMs != null)
                seen.WholeFightsWith++;
        }
        else if (fight.EndMs - fight.SeenFromMs is >= ShortFightMs and var without)
        {
            seen.FightsWithout++;
            seen.WithoutMs.Add((int)without);
            if (fight.StartMs != null)
                seen.WholeWithoutMs.Add((int)without);
        }
    }

    private static void AddFirstCast(CombatObservation seen, Fight fight, FightCast cast)
    {
        if (fight.StartMs is { } start && !fight.IsInterrupted(start, cast.TimeMs))
        {
            seen.AddFirst((int)fight.ActiveMs(start, cast.TimeMs), (int)fight.ActiveMs(fight.Reactions.Where(reacted => reacted <= cast.TimeMs).Append(start).Max(), cast.TimeMs));
            if (fight.FlaggedMs is { } flagged && cast.TimeMs - start <= FightRecorder.SameUpdateMs)
                seen.AddAtLateReaction((int)fight.ActiveMs(flagged, cast.TimeMs));
        }
        else if (fight.StartMs == null)
            seen.FirstInSight.Add((int)(cast.TimeMs - fight.SeenFromMs));
        if (cast.HealthPct is { } health)
            seen.HealthOfFirst.Add(health);
        // it goes down only, so the last one is the lowest
        if (fight.Health.FindLastIndex(h => cast.TimeMs - h.TimeMs >= SurelyFreeMs) is >= 0 and var known)
            seen.HealthBefore.Add(fight.Health[known].Pct);
    }
}
