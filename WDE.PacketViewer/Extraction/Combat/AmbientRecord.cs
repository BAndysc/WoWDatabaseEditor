using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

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
    /// <summary>The same hit ends the creature: this is all what comes of it.</summary>
    public bool IsItsLast { get; init; }
    /// <summary>An event of the hit in the script of the creature does it. When a player clicks, the scene of the click does it, and some spells cast the other one on their own.</summary>
    public bool IsOfScript(IDbcSpellService spells) => (!Reaction.ByClick || IsItsLast) && Reaction is { GoesOn: false, IsChain: false } && (spells.SpellCount == 0 || spells.Exists(Reaction.Spell)) && !IsOfSpell(spells) &&
                                                       (Seen.MostFrequentTarget != null || IsOnCaster || !spells.NeedsTarget(Reaction.Spell));
    /// <summary>It answers to the player who cast the spell at it.</summary>
    public bool IsOnCaster => Reaction is { Source: HitSource.Player or HitSource.Item or HitSource.Click } && Seen.OnPlayers * 2 > Seen.Count;
    /// <summary>The spell of the hit casts it.</summary>
    public bool IsOfSpell(IDbcSpellService spells) => spells.TriggeredSpells(Reaction.To).Contains(Reaction.Spell);
}

/// <summary>The emotes which creatures play outside of fights when a spell of another one hits them, e.g. a parry.</summary>
/// <param name="To">the spell</param>
/// <param name="Count">how many of the hits they answered</param>
/// <param name="Hits">how many there were</param>
/// <param name="Seen">the emotes</param>
public readonly record struct EmoteAnswer(uint To, int Count, int Hits, AmbientObservation Seen);

/// <summary>What the creatures of one entry do outside of combat.</summary>
public sealed class AmbientRecord
{
    public required uint Entry { get; init; }
    public Dictionary<AmbientKey, AmbientObservation> Actions { get; } = new();
    /// <summary>Which it casts soon after it comes somewhere: scripts of the points of its path do that, and no timer.</summary>
    public IReadOnlySet<uint> SpellsOfArrivals { get; set; } = new HashSet<uint>();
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
        var units when seen.UnitsAlike * 4 < units => AmbientShare.Few,
        var units when seen.UnitsAlike * 2 < units => AmbientShare.Some,
        _ => AmbientShare.Most
    };

    /// <summary>A script of the entry can have it: what only some do belongs to their spawns, the others must not get it. A random line can be rare.</summary>
    public bool IsOfEntry(AmbientKey key, AmbientObservation seen) => ShareOf(seen) switch
    {
        AmbientShare.Most => true,
        AmbientShare.Some => key.Kind == AmbientKind.Lines,
        _ => false
    };

    /// <summary>How long the creatures whose spawn was seen were in sight after it, until they fought, in milliseconds.</summary>
    internal List<long> SeenFromSpawn { get; } = [];
    /// <summary>In percent of the spawns.</summary>
    private const int MostSpawns = 80;

    /// <summary>A spell which nearly all of them cast once, so long after they spawned. (What comes with the spawn is in the record of the fights.)</summary>
    /// <returns>null = it is something else</returns>
    public TimeRange? OnceAfterSpawn(AmbientKey key, AmbientObservation seen, IDbcSpellService spells) =>
        key.Kind == AmbientKind.Spell && seen.OnceAfterSpawn is { } after && after.Max > FightRecorder.TimeOfSpawnSpell(spells, key.Spell, seen.OnSelf == seen.Count) && Amounts.IsAtLeast(seen.Count, SeenFromSpawn.Count(ms => ms > after.Max), MostSpawns) ? after : null;

    /// <summary>What they cast because a spell of somebody else hit them: no timer does it, so it is no action.</summary>
    public IReadOnlyDictionary<uint, AmbientAnswer> Answers { get; internal set; } = new Dictionary<uint, AmbientAnswer>();
    /// <summary>No timer plays them, so they are no action. null = no spell makes them play an emote</summary>
    public EmoteAnswer? EmotesOfHits { get; internal set; }
    /// <summary>null = no spell makes them speak</summary>
    public HitLines? LinesOfHits { get; internal set; }
    /// <summary>Finds at whom the spells are thrown whose packets have only a place.</summary>
    /// <param name="all">the creatures of the sniffs</param>
    /// <param name="spells">of the client</param>
    internal void FindScattered(IReadOnlyList<SniffedObject> all, IDbcSpellService spells)
    {
        foreach (var (key, seen) in Actions)
            if (key.Kind == AmbientKind.Spell && seen.Aimed.Count >= ScatteredAim.MinCasts && spells.NeedsPlace(key.Spell))
                seen.Scattered = ScatteredAim.Find(seen.Aimed, all);
    }

    /// <summary>The spells which end the creature when they hit it.</summary>
    public IReadOnlyList<HitEnd> EndsOfHits { get; internal set; } = [];
    internal SpellReactions Hits { get; } = new();
    /// <summary>How many emotes came in the moment in which each spell hit the creature.</summary>
    internal Dictionary<uint, int> EmotesAtHits { get; } = new();

    private const int MinEmotesOfHits = 5;
    /// <summary>In percent of the emotes, and of the hits.</summary>
    private const int MostEmotesOfHits = 80, MostAnsweredHits = 50;

    internal EmoteAnswer? FindEmotesOfHits(AmbientObservation emotes) =>
        EmotesAtHits.Count > 0 && EmotesAtHits.MaxBy(e => e.Value) is var (to, count) && Hits.CountOfHits(to) is var times && count >= MinEmotesOfHits
        && Amounts.IsAtLeast(count, emotes.Count, MostEmotesOfHits) && Amounts.IsAtLeast(count, times, MostAnsweredHits) ? new EmoteAnswer(to, count, times, emotes) : null;

    /// <summary>What answers to several spells of players, an answer for each of them.</summary>
    public IReadOnlyList<AmbientAnswer> AnswersToSeveral { get; internal set; } = [];

    /// <summary>When each of the casts came with a hit, and most of these hits made it cast, it is no action any more.</summary>
    internal IReadOnlyList<AmbientAnswer> TakeAnswersToSeveral(uint spell)
    {
        if (!Actions.TryGetValue(AmbientKey.Of(spell), out var seen))
            return [];
        var answers = !seen.AnswersPlayers ? [.. Hits.FindInTheMoment(spell).Select(reaction => new AmbientAnswer(reaction, seen))] : seen.HitsOfPlayers.Where(hit => hit.Value * 3 >= Hits.CountOfHits(hit.Key) * 2)
            .Select(hit => new AmbientAnswer(new SpellReaction(spell, hit.Key, default, hit.Value, HitSource.Player, Hits.CountOfHits(hit.Key), hit.Value), seen)).ToList();
        if (answers.Count > 0)
            Actions.Remove(AmbientKey.Of(spell));
        return answers;
    }

    /// <summary>The answers of which a script of the core is the reason, with the script of the spell which hits.</summary>
    public IReadOnlyList<(AmbientAnswer Answer, CoreSpellScript Script)> AnswersOfCore { get; private set; } = [];

    /// <summary>The same for the spells which end the creature.</summary>
    public IReadOnlyList<(HitEnd End, CoreSpellScript Script)> EndsOfCore { get; private set; } = [];

    /// <param name="scripts">of the core, by the spell</param>
    internal void TakeOutAnswersOf(IReadOnlyDictionary<uint, string> scripts)
    {
        EndsOfCore = [.. EndsOfHits.Where(e => scripts.ContainsKey(e.Hit)).Select(e => (e, new CoreSpellScript(e.Hit, scripts[e.Hit])))];
        EndsOfHits = [.. EndsOfHits.Where(e => !scripts.ContainsKey(e.Hit))];
        var ofCore = Answers.Values.Concat(AnswersToSeveral).Where(a => scripts.ContainsKey(a.Reaction.To)).ToList();
        if (ofCore.Count == 0)
            return;
        AnswersOfCore = [.. ofCore.Select(a => (a, new CoreSpellScript(a.Reaction.To, scripts[a.Reaction.To])))];
        Answers = Answers.Where(a => !scripts.ContainsKey(a.Value.Reaction.To)).ToDictionary();
        AnswersToSeveral = [.. AnswersToSeveral.Where(a => !scripts.ContainsKey(a.Reaction.To))];
    }

    /// <summary>All which they cast outside of fights.</summary>
    internal IReadOnlyCollection<uint> Spells => [.. Actions.Keys.Where(a => a.Kind == AmbientKind.Spell).Select(a => a.Spell).Concat(Answers.Keys).Concat(AnswersToSeveral.Select(a => a.Reaction.Spell)).Distinct()];

    /// <summary>All which they say outside of fights.</summary>
    internal IReadOnlyCollection<string> Texts =>
        [.. (Actions.GetValueOrDefault(AmbientKey.Lines)?.Lines.Keys ?? Enumerable.Empty<string>()).Concat(LinesOfHits?.Line.Texts ?? []).Distinct()];

    /// <summary>What scripts besides the ones of the creature make it do.</summary>
    public IReadOnlyList<DeedOfOther> DeedsOfOthers { get; private set; } = [];

    /// <param name="others">spells and lines which need no script of the creature</param>
    internal void TakeOut(IReadOnlyList<DeedOfOther> others)
    {
        if (others.Count == 0)
            return;
        DeedsOfOthers = others;
        var keys = others.Select(o => o.What).ToHashSet();
        bool IsOfOther(uint spell) => keys.Contains(AmbientKey.Of(spell));
        foreach (var key in keys)
            Actions.Remove(key);
        Answers = Answers.Where(a => !IsOfOther(a.Key)).ToDictionary();
        AnswersToSeveral = [.. AnswersToSeveral.Where(a => !IsOfOther(a.Reaction.Spell))];
        if (keys.Contains(AmbientKey.Lines))
            LinesOfHits = null;
        foreach (var run in Runs)
            run.RemoveAll(cast => IsOfOther(cast.Spell));
        foreach (var pause in Pauses.Keys.Where(p => IsOfOther(p.First) || keys.Contains(p.Then)).ToList())
            Pauses.Remove(pause);
    }

    /// <summary>Takes out what an aura of the database casts already.</summary>
    /// <param name="auras">which the creature always has</param>
    /// <param name="spells">tells what they cast</param>
    internal void TakeOutCastsOf(IReadOnlyCollection<uint> auras, IDbcSpellService spells)
    {
        bool IsOfAura(uint spell) => spell != 0 && auras.Any(aura => spells.CastsAgainAndAgain(aura, spell));
        foreach (var key in Actions.Keys.Where(k => k.Kind == AmbientKind.Spell && IsOfAura(k.Spell)).ToList())
            Actions.Remove(key);
        foreach (var run in Runs)
            run.RemoveAll(cast => IsOfAura(cast.Spell));
        foreach (var pause in Pauses.Keys.Where(p => IsOfAura(p.First) || p.Then.Kind == AmbientKind.Spell && IsOfAura(p.Then.Spell)).ToList())
            Pauses.Remove(pause);
    }

    /// <summary>The casts which always come so long after an answer.</summary>
    public IReadOnlyList<SpellStep> StepsOfAnswers { get; internal set; } = [];
    /// <summary>How many of them died.</summary>
    public int Deaths { get; internal set; }
    /// <summary>The creature always dies with the hit, so the script of its death has it. Only for hits of players: the observer of the fights knows the ones of creatures, and takes them for the reason.</summary>
    public bool IsOfDeath(AmbientAnswer answer) => answer.Reaction.Source is HitSource.Player or HitSource.Item && answer.Seen.IsOfOwnDeath && answer.Seen.AtOwnDeath * 2 >= Deaths;

    /// <summary>In milliseconds: both are of one step.</summary>
    private const int SameStepMs = 250;
    private const int MinSameSteps = 2;

    /// <summary>What the creatures cast in the same moment, a little earlier, nearly every time they were seen casting the spell.</summary>
    internal uint? SpellRightBefore(uint spell)
    {
        var key = AmbientKey.Of(spell);
        if (Actions.GetValueOrDefault(key) is not { Count: >= MinSameSteps } casts)
            return null;
        foreach (var ((first, then), pauses) in Pauses)
            if (then == key && first != spell && Amounts.IsAtLeast(pauses.Count(pause => pause <= SameStepMs), casts.Count, AlwaysTogether))
                return first;
        return null;
    }

    /// <summary>How many times two different things came in the same moment.</summary>
    internal Dictionary<(AmbientKey First, AmbientKey Then), int> SameMoments { get; } = new();

    /// <summary>In percent of both.</summary>
    private const int AlwaysTogether = 95;

    /// <summary>A gesture, a line or a cast which always comes in the moment of another one: one event does both.</summary>
    /// <returns>the key of both, null = it comes alone</returns>
    public AmbientKey? TogetherOf(AmbientKey key)
    {
        foreach (var ((first, then), times) in SameMoments)
            if ((first == key || then == key) && first.Kind != then.Kind && Actions.TryGetValue(first, out var one) && Actions.TryGetValue(then, out var other)
                && times + SameMoments.GetValueOrDefault((then, first)) is >= MinParts and var both && Amounts.IsAtLeast(both, Math.Max(one.Count, other.Count), AlwaysTogether))
                return first.Kind < then.Kind ? first : then;
        return null;
    }

    public bool WasHitBy(uint spell) => Hits.WasHitBy(spell);

    /// <summary>What they channel without an end, e.g. a beam. It is no action.</summary>
    public IReadOnlyList<EndlessChannel> EndlessChannels { get; internal set; } = [];
    internal Dictionary<uint, ChannelSights> ChannelSights { get; } = new();
    internal ChannelSights SightsOf(uint channel) => ChannelSights.TryGetValue(channel, out var sights) ? sights : ChannelSights[channel] = new ChannelSights();
    /// <summary>Something else than their script makes them channel these.</summary>
    internal HashSet<uint> TriggeredChannels { get; } = [];
    /// <summary>The creatures which did not channel anything when the player saw them, and did not fight.</summary>
    internal HashSet<string> SeenIdle { get; } = [];

    /// <summary>The casts of each creature without a break.</summary>
    internal List<List<TimedCast>> Runs { get; } = new();
    /// <summary>The spells which share one timer.</summary>
    public IReadOnlyList<SpellChoice> Choices => choices ??= SpellChoices.Find([.. Runs.Select(run => run.Where(cast => !Parts.ContainsKey(cast.Spell)).ToList())]);
    private IReadOnlyList<SpellChoice>? choices;

    /// <summary>The pauses from the last cast of a spell to the next one of another.</summary>
    internal Dictionary<(uint First, AmbientKey Then), List<int>> Pauses { get; } = new();

    /// <summary>What follows a spell: other spells, and the emotes when it has only one.</summary>
    public IReadOnlyDictionary<AmbientKey, AmbientFollow> Follows => follows ??= FindFollows();
    private Dictionary<AmbientKey, AmbientFollow>? follows;

    /// <summary>The spells which are only cast in the moment of another one, by the spell. The other one is cast alone, too: its event casts both now and then.</summary>
    public IReadOnlyDictionary<uint, AmbientFollow> Parts => parts ??= FindParts();
    private Dictionary<uint, AmbientFollow>? parts;

    private const int MinParts = 5;
    /// <summary>In milliseconds.</summary>
    internal const int SameMoment = 50;

    private Dictionary<uint, AmbientFollow> FindParts()
    {
        var together = new Dictionary<(uint First, uint Then), int>();
        foreach (var run in Runs)
            for (int i = 1; i < run.Count; ++i)
                if (run[i].TimeMs - run[i - 1].TimeMs <= SameMoment && run[i].Spell != run[i - 1].Spell)
                {
                    together[(run[i - 1].Spell, run[i].Spell)] = together.GetValueOrDefault((run[i - 1].Spell, run[i].Spell)) + 1;
                    together[(run[i].Spell, run[i - 1].Spell)] = together.GetValueOrDefault((run[i].Spell, run[i - 1].Spell)) + 1;
                }
        var count = Runs.SelectMany(run => run).CountBy(cast => cast.Spell).ToDictionary();
        var result = new Dictionary<uint, AmbientFollow>();
        foreach (var ((first, then), times) in together)
            if (times >= MinParts && Amounts.IsAtLeast(times, count[then], MostlyFollows) && !Amounts.IsAtLeast(times, count[first], MostlyFollows))
                result.TryAdd(then, new AmbientFollow(first, 0, times));
        return result;
    }

    private const int MinFollows = 3;
    /// <summary>In milliseconds: a timer of the server is that exact.</summary>
    private const int SamePause = 400;
    /// <summary>In percent of the casts of both spells: the other one can be out of sight.</summary>
    private const int MostlyFollows = 80;

    private Dictionary<AmbientKey, AmbientFollow> FindFollows()
    {
        int CountOf(AmbientKey key) => Actions.TryGetValue(key, out var seen) ? seen.Count : 0;
        var result = new Dictionary<AmbientKey, AmbientFollow>();
        // with the longest pause first: a chain hangs on its first spell
        foreach (var ((first, then), pauses) in Pauses.OrderByDescending(p => p.Value.Average()))
            if (pauses.Count >= MinFollows && pauses.Max() - pauses.Min() <= SamePause && Amounts.IsAtLeast(pauses.Count, Math.Max(CountOf(AmbientKey.Of(first)), CountOf(then)), MostlyFollows) &&
                !result.ContainsKey(AmbientKey.Of(first)) && result.Values.All(f => AmbientKey.Of(f.First) != then) &&
                (then.Kind != AmbientKind.Emotes || Actions.GetValueOrDefault(then)?.Emotes.Count == 1))
                result.TryAdd(then, new AmbientFollow(first, (pauses.Min() + pauses.Max()) / 2, pauses.Count));
        return result;
    }

    private const int MinSteps = 5;
    /// <summary>In percent of the casts: before the others the first one was out of sight.</summary>
    private const int MostSteps = 70;
    /// <summary>To both sides of the usual pause, in milliseconds: the creature flies or walks for a part of the time.</summary>
    private const int NearPause = 1000;
    /// <summary>When the first one is cast more often, anything comes that long after it by chance.</summary>
    private const int LeastPauseOfFirst = 8 * NearPause;

    /// <summary>What nearly always comes about the same time after a spell, which is also cast without it: a step of what starts that spell, and no timer.</summary>
    /// <returns>null = it comes at any time</returns>
    public AmbientFollow? StepAfter(AmbientKey key)
    {
        if (!Actions.TryGetValue(key, out var seen) || seen.Count < MinSteps)
            return null;
        AmbientFollow? best = null;
        foreach (var ((first, then), pauses) in Pauses)
        {
            if (then != key || pauses.Count < MinSteps || Actions.GetValueOrDefault(AmbientKey.Of(first)) is not { Intervals: { Count: > 0 } between } || CombatTimes.Median(between) < LeastPauseOfFirst)
                continue;
            var usual = CombatTimes.Median(pauses);
            var times = usual <= SameMoment ? 0 : pauses.Count(p => Math.Abs(p - usual) <= NearPause);
            if (times > (best?.Times ?? 0) && Amounts.IsAtLeast(times, seen.Count, MostSteps))
                best = new AmbientFollow(first, usual, times);
        }
        return best;
    }

    /// <summary>Only some creatures did it, but those which cast this spell: who did not cast it had no reason for it.</summary>
    /// <returns>null = there is no such spell</returns>
    public AmbientFollow? CauseOfFew(AmbientKey key, AmbientObservation seen)
    {
        AmbientFollow? best = null;
        foreach (var ((first, then), pauses) in Pauses)
        {
            if (then != key || pauses.Count < MinFollows)
                continue;
            // (it can do it more than once after the spell)
            var earliest = pauses.Min();
            List<int> next = [.. pauses.Where(p => p - earliest <= NearPause)];
            if (next.Count >= MinFollows && next.Count > (best?.Times ?? 0) && Amounts.IsAtLeast(next.Count, seen.Units.Count, MostlyFollows) &&
                (!Actions.TryGetValue(AmbientKey.Of(first), out var cause) || Amounts.IsAtLeast(next.Count, cause.Count, MostlyFollows)))
                best = new AmbientFollow(first, CombatTimes.Median(next), next.Count);
        }
        return best;
    }

    /// <summary>A buff which each casts on itself. The most creatures which could do it in the time of the buff did.</summary>
    private bool IsOwnBuff(AmbientObservation seen, int durationMs) =>
        seen.IsOwnBuff(durationMs) && seen.SeenFor.Count(ms => ms > durationMs) is var with && SeenFor.Count(ms => ms > durationMs) <= with * 2;

    /// <summary>In milliseconds.</summary>
    private const int MomentOfSpawn = 500;

    /// <summary>A buff which they have from the spawn on, and nothing tells that it is cast again when it is over.</summary>
    internal bool IsOnlyOfSpawn(AmbientObservation buff, int durationMs) =>
        buff.Intervals.Count == 0 && buff.AfterSpawn.Count == buff.Count && buff.AfterSpawn.TrueForAll(ms => ms <= MomentOfSpawn) && SeenFor.TrueForAll(ms => ms <= durationMs);

    /// <returns>null = it is no buff which the creatures cast on themselves</returns>
    public int? BuffDurationOf(AmbientKey key, AmbientObservation seen, IDbcSpellService spells) =>
        key.Kind == AmbientKind.Spell && !seen.IsFarewell && spells.BuffDurationOf(key.Spell) is { } duration && IsOwnBuff(seen, duration) ? duration : null;

    /// <summary>How long each creature was seen outside of combat, in milliseconds.</summary>
    public List<long> SeenFor { get; } = new();
}
