using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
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
    Lines,
    /// <summary>The creature goes away, and the player gets a credit: only an answer to a hit.</summary>
    End
}

/// <summary>What is repeated. Only a spell has an id.</summary>
public readonly record struct AmbientKey(AmbientKind Kind, uint Spell = 0)
{
    public static readonly AmbientKey Emotes = new(AmbientKind.Emotes), Lines = new(AmbientKind.Lines);
    public static AmbientKey Of(uint spell) => new(AmbientKind.Spell, spell);
}

/// <param name="Emote">the only one which some creatures play</param>
/// <param name="Units">their guids</param>
/// <param name="EmotesOfOthers">how often the others play each of theirs</param>
internal readonly record struct OneGesture(uint Emote, IReadOnlySet<string> Units, IReadOnlyDictionary<uint, int> EmotesOfOthers);

/// <param name="Unit">the guid of the creature</param>
/// <param name="Usual">the middle half of its pauses</param>
public readonly record struct UnitTimer(string Unit, TimeRange Usual);

/// <summary>Creatures of one entry which do the same with another timer.</summary>
public sealed record DifferentTimers(IReadOnlyList<UnitTimer> Fast, IReadOnlyList<UnitTimer> Slow)
{
    public static TimeRange RangeOf(IReadOnlyList<UnitTimer> units) => new(units.Min(u => u.Usual.Min), units.Max(u => u.Usual.Max));
}

/// <summary>One thing which the creatures of an entry do outside of combat.</summary>
public sealed class AmbientObservation
{
    /// <summary>The next line is always the same one: a monologue. A random one follows sometimes.</summary>
    private const float SameNext = 0.8f;
    private const int FewLines = 3;

    private readonly Dictionary<(string line, string next), int> followedBy = new();

    /// <summary>The first event of each line, and how many times it was said.</summary>
    public SeenLines Lines { get; } = new();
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
        Lines.Add(e);
        if (!linesOf.TryGetValue(e.Guid ?? "", out var own))
            own = linesOf[e.Guid ?? ""] = new HashSet<string>();
        own.Add(e.Text!);
        if (before != null)
            followedBy[(before, e.Text!)] = followedBy.GetValueOrDefault((before, e.Text!)) + 1;
    }

    public List<int> Intervals { get; } = new();
    public Dictionary<uint, int> Emotes { get; } = new();
    /// <summary>What each creature plays, by its guid.</summary>
    private readonly Dictionary<string, Dictionary<uint, int>> emotesOf = [];

    /// <summary>The creatures, by which emotes they choose from.</summary>
    internal IReadOnlyList<EmoteSet> EmoteSets => EmoteSet.Find(emotesOf);

    internal void AddEmote(string unit, uint emote)
    {
        Emotes[emote] = Emotes.GetValueOrDefault(emote) + 1;
        if (!emotesOf.TryGetValue(unit, out var own))
            own = emotesOf[unit] = [];
        own[emote] = own.GetValueOrDefault(emote) + 1;
        if (lastEmotes.TryGetValue(unit, out var before))
        {
            followingEmotes++;
            if (before != emote)
                changedEmotes++;
        }
        lastEmotes[unit] = emote;
    }

    private readonly Dictionary<string, uint> lastEmotes = [];
    /// <summary>How many came after another one of the same creature, and how many of them were not the same again.</summary>
    private int followingEmotes, changedEmotes;
    /// <summary>With fewer it can be chance.</summary>
    private const int LeastFollowing = 20;
    /// <summary>A random choice changes the emote so many times more often.</summary>
    private const int RarerChanges = 3;
    /// <summary>The same emote comes many times in a row before another one does: nobody chooses one by chance each time.</summary>
    public bool HasRunsOfEmotes
    {
        get
        {
            if (Emotes.Count < 2 || followingEmotes < LeastFollowing)
                return false;
            double all = Emotes.Values.Sum();
            var changesByChance = followingEmotes * (1 - Emotes.Values.Sum(times => times / all * (times / all)));
            return changedEmotes * RarerChanges < changesByChance;
        }
    }

    /// <summary>The creatures which do the same as the busiest one. One which only kneels does something else than one which talks.</summary>
    public IEnumerable<string> DoingTheSame
    {
        get
        {
            var busiest = emotesOf.Count == 0 ? null : emotesOf.Values.MaxBy(e => e.Values.Sum());
            return busiest == null ? Units : Units.Where(unit => !emotesOf.TryGetValue(unit, out var own) || own.Keys.Any(busiest.ContainsKey));
        }
    }
    public int UnitsAlike => DoingTheSame.Count();

    /// <summary>With fewer emotes of a creature it can be chance.</summary>
    private const int EnoughOwnEmotes = 12;
    /// <summary>In percent: one which plays only one emote can have an answer, too.</summary>
    private const int OnlyOnePct = 98;
    /// <summary>A choice of several emotes: so many of them, each more than once.</summary>
    private const int FewestInChoice = 3;

    /// <summary>Some creatures play only one of the emotes, e.g. they drink, while others of the entry play many: two scripts. null = all are alike</summary>
    internal OneGesture? FindOneGesture()
    {
        var often = emotesOf.Where(own => own.Value.Values.Sum() >= EnoughOwnEmotes).ToList();
        var single = often.Where(own => Amounts.IsAtLeast(own.Value.Values.Max(), own.Value.Values.Sum(), OnlyOnePct))
            .GroupBy(own => own.Value.MaxBy(e => e.Value).Key, own => own.Key).MaxBy(units => units.Count());
        if (single == null || !often.Exists(own => own.Value.Values.Count(times => times > 1) >= FewestInChoice))
            return null;
        var units = single.ToHashSet();
        var others = emotesOf.Where(own => !units.Contains(own.Key)).SelectMany(own => own.Value).GroupBy(e => e.Key, e => e.Value).ToDictionary(e => e.Key, e => e.Sum());
        return new OneGesture(single.Key, units, others);
    }

    /// <summary>With fewer a rare one can be a part of the choice.</summary>
    private const int EnoughForStrays = 30;
    /// <summary>In percent, of the emote which it plays nearly always.</summary>
    private const int NearlyAlways = 80;

    /// <summary>The emotes of its timer: one which was seen once beside many of another one was of something else, e.g. of a talk.</summary>
    internal IReadOnlyDictionary<uint, int> EmotesOfTimer => WithoutStrays(FindOneGesture() is { } gesture ? gesture.EmotesOfOthers : Emotes);

    /// <param name="emotes">how often each was seen</param>
    internal static IReadOnlyDictionary<uint, int> WithoutStrays(IReadOnlyDictionary<uint, int> emotes) =>
        emotes.Values.Sum() is var all && all >= EnoughForStrays && Amounts.IsAtLeast(emotes.Values.Max(), all, NearlyAlways)
            ? emotes.Where(e => e.Value > 1).ToDictionary(e => e.Key, e => e.Value) : emotes;

    /// <summary>What it takes into its hands for the emotes.</summary>
    internal HeldForEmotes Held { get; } = new();
    /// <summary>What was heard in the same moment.</summary>
    internal Dictionary<uint, int> Sounds { get; } = [];
    /// <summary>In percent.</summary>
    private const int MostlyHeard = 80;
    /// <summary>The sound which comes with nearly all of them. null = none, or it depends on something</summary>
    public uint? Sound => Sounds.Count > 0 && Sounds.MaxBy(s => s.Value) is var (sound, times) && Count > 1 && Amounts.IsAtLeast(times, Count, MostlyHeard) ? sound : null;

    public Dictionary<uint, int> TargetEntries { get; } = new();
    public HashSet<string> Units { get; } = new();
    public List<int> Packets { get; } = new();
    public int Count { get; set; }
    public int OnSelf { get; set; }
    /// <summary>So many of its targets died soon after it.</summary>
    public int TargetsDied { get; set; }
    /// <summary>In percent of the casts.</summary>
    private const int MostDie = 60;
    /// <summary>The spell looks like it kills.</summary>
    public bool KillsTarget => TargetsDied >= EnoughTargets && Amounts.IsAtLeast(TargetsDied, Count - OnSelf, MostDie);
    /// <summary>The casts which had a place and no target, only the first ones.</summary>
    internal List<AimedCast> Aimed { get; } = new();
    internal const int MaxAimed = 200;
    /// <summary>So far away from the caster they landed.</summary>
    public List<float> AimedYards { get; } = new();
    private const float FarYards = 10;
    private const int EnoughFar = 3;
    /// <summary>It is thrown at places far away. null = not each time, or not known.</summary>
    public TimeRange? ThrownYards => AimedYards.Count >= EnoughFar && AimedYards.Min() >= FarYards ? new TimeRange((int)AimedYards.Min(), (int)AimedYards.Max()) : null;
    /// <summary>At whom these casts were thrown, null = not known.</summary>
    internal ScatteredAim? Scattered { get; set; }
    /// <summary>How many came in the moment in which a spell of a player hit the creature.</summary>
    public int AtHitsOfPlayers { get; set; }
    /// <summary>How many of them came with each spell.</summary>
    public Dictionary<uint, int> HitsOfPlayers { get; } = [];
    /// <summary>How many came right before the creature died.</summary>
    public int AtOwnDeath { get; set; }

    private const int MinHits = 3;
    /// <summary>In percent.</summary>
    private const int NearlyAll = 95;

    /// <summary>What players do to it makes it cast, with more than one spell.</summary>
    public bool AnswersPlayers => AtHitsOfPlayers >= MinHits && Amounts.IsAtLeast(AtHitsOfPlayers, Count, NearlyAll);
    public bool IsOfOwnDeath => Count > 0 && Amounts.IsAtLeast(AtOwnDeath, Count, NearlyAll);

    /// <summary>The longest pause of a timer is so many times its shortest one, not more.</summary>
    public const int MaxSpread = 10;
    /// <summary>Gestures of a talk, a dance of many steps, reactions: no timer makes such pauses.</summary>
    public bool IsIrregular => Intervals.Count > 0 && Intervals.Max() > Intervals.Min() * MaxSpread;

    /// <summary>The pauses of each creature, by its guid.</summary>
    private readonly Dictionary<string, List<int>> pausesOf = new();
    /// <summary>With fewer pauses nobody knows the timer of a creature.</summary>
    private const int EnoughOwnPauses = 8;
    /// <summary>These are enough when the timers are far from each other.</summary>
    private const int FewOwnPauses = 4;
    /// <summary>So many times longer.</summary>
    private const int FarFrom = 2;
    /// <summary>In percent of the creatures: fewer were only disturbed.</summary>
    private const int EnoughOthers = 25;

    /// <summary>The pauses in the order of time, each list as long as the creature was in sight and out of fights.</summary>
    private readonly List<List<int>> series = [];
    private readonly Dictionary<string, List<int>> lastSeries = new();

    /// <summary>The first time since the creature came into sight, or since its fight.</summary>
    internal void StartSeries(string unit)
    {
        Runs++;
        series.Add(lastSeries[unit] = []);
    }

    /// <summary>The longest pause in which the creature was always in sight, in milliseconds.</summary>
    public int LongestPauseInSight { get; private set; }

    /// <param name="unit">the creature</param>
    /// <param name="ms">since the last time</param>
    /// <param name="inSight">false = it was out of sight for a moment</param>
    internal void AddPause(string unit, int ms, bool inSight = true)
    {
        Intervals.Add(ms);
        if (inSight)
            LongestPauseInSight = Math.Max(LongestPauseInSight, ms);
        if (lastSeries.TryGetValue(unit, out var last))
            last.Add(ms);
        if (!pausesOf.TryGetValue(unit, out var own))
            own = pausesOf[unit] = [];
        own.Add(ms);
    }

    /// <summary>null = it does not come several times in a row</summary>
    internal ActionRounds? FindRounds() => ActionRounds.Find(series);

    /// <summary>The creatures which wait longer each time than the others do: they do something else, at other spawns or for another step of a quest.</summary>
    /// <returns>null = all have the same timer, or nobody can tell</returns>
    public DifferentTimers? FindDifferentTimers()
    {
        return FindDifferentTimers(EnoughOwnPauses, 1) ?? FindDifferentTimers(FewOwnPauses, FarFrom);
    }

    private DifferentTimers? FindDifferentTimers(int enough, int timesLonger)
    {
        var units = pausesOf.Where(p => p.Value.Count >= enough).Select(p => new UnitTimer(p.Key, CombatTimes.Middle(p.Value))).OrderBy(u => u.Usual.Min).ToList();
        for (int i = 1; i < units.Count; ++i)
            if (units[i].Usual.Min > units[..i].Max(u => u.Usual.Max) * timesLonger && Amounts.IsAtLeast(Math.Min(i, units.Count - i), units.Count, EnoughOthers))
                return new DifferentTimers(units[..i], units[i..]);
        return null;
    }

    private const int ManyPauses = 20;
    /// <summary>The longest of the usual pauses is so many times the shortest one.</summary>
    private const int UsualSpread = 3;
    /// <summary>In percent of the pauses. Gestures of a talk have some pauses of about the same length, too.</summary>
    private const int MostPauses = 80, MostPausesOfEmotes = 90;
    /// <summary>The first of so many can be too short.</summary>
    private const int ShortOutliers = 20;
    /// <summary>In percent of the others: a timer is never early, so what is nearly as long belongs to it.</summary>
    private const int NearlyAsLong = 80;

    /// <summary>No timer plays these emotes, not even one which was interrupted.</summary>
    public bool IsNoTimerOfEmotes => IsIrregular && !(RegularPauses is { } usual && Amounts.IsAtLeast(Intervals.Count(pause => pause <= usual.Max), Intervals.Count, MostPausesOfEmotes));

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
            return Amounts.IsAtLeast(last - first + 1, sorted.Count, MostPauses)
                ? new TimeRange(sorted.Find(pause => Amounts.IsAtLeast(pause, sorted[first], NearlyAsLong)), sorted[last]) : null;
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
    /// <summary>How many times the creature despawned right after it.</summary>
    internal int BeforeDespawn { get; set; }
    /// <summary>How long after it, in milliseconds.</summary>
    internal List<int> DespawnedAfter { get; } = new();
    private const int AtOnceGoneMs = 1000;
    private const int LeastGone = 2;
    /// <summary>It vanished at once each time it did it: null = not always, or too rarely seen.</summary>
    internal int? GoneAfterMs => DespawnedAfter.Count >= LeastGone && DespawnedAfter.Count == Count && DespawnedAfter.Max() <= AtOnceGoneMs ? CombatTimes.Median(DespawnedAfter) : null;
    /// <summary>Each time. (The last one of a timer can come right before the end, too.)</summary>
    public bool IsFarewell => BeforeDespawn >= BuffedUnits && BeforeDespawn == Count;

    /// <summary>How many times each creature did it from its spawn to its despawn.</summary>
    internal List<int> TimesInLife { get; } = new();
    private const int EnoughLives = 5;
    /// <summary>All creatures did it so many times, and then were silent for longer than any pause: steps of a list, no endless timer. null = no such number</summary>
    public int? TimesOfAll => TimesInLife.Count >= EnoughLives && TimesInLife[0] is > 1 and var times && TimesInLife.TrueForAll(t => t == times) &&
                              SilentAfter.Min() > Intervals.Max() ? times : null;

    /// <summary>How long after its spawn each creature did it the first time, in milliseconds.</summary>
    internal List<int> AfterSpawn { get; } = new();
    private const int EnoughSpawns = 3;
    /// <summary>In milliseconds: a timer of the spawn is short, and nearly the same for all.</summary>
    private const int MaxAfterSpawn = 10_000, SpawnSpread = 1500;
    /// <summary>The first time after the spawn, when it is a timer. null = nobody saw enough spawns, or the times are too different</summary>
    public TimeRange? FirstAfterSpawn => AfterSpawn.Count >= EnoughSpawns && TimeRange.Of(AfterSpawn) is { Max: <= MaxAfterSpawn } after && after.Length <= SpawnSpread ? after : null;
    /// <summary>It came only once, always after a spawn.</summary>
    internal TimeRange? OnceAfterSpawn => Intervals.Count == 0 && AfterSpawn.Count == Count && !AnswersPlayers ? FirstAfterSpawn : null;

    /// <summary>In percent of the time: a list with several steps varies a bit more than one timer.</summary>
    private const int LateSpread = 10;
    /// <summary>It came once in each life, always about as long after the spawn, but too late for a timer: a step of what starts with the spawn. null = no such time</summary>
    public TimeRange? LateAfterSpawn => Intervals.Count == 0 && !AnswersPlayers && AfterSpawn.Count >= EnoughSpawns && TimeRange.Of(AfterSpawn) is { Max: > MaxAfterSpawn } after
        && (long)after.Length * 100 <= (long)after.Min * LateSpread ? after : null;

    private const int MinStops = 3;
    /// <summary>A silence of so many of its longest pauses is no pause of the timer.</summary>
    private const int LongSilence = 3;
    /// <summary>Creatures in sight for long do it a few times, and not before nor after: something starts it, and no timer.</summary>
    public bool Stops => Intervals.Count > 0 && (StopsForLong || IsShortSeries);
    private bool StopsForLong => Intervals.Max() * LongSilence is var longest &&
        SilentBefore.Count(ms => ms > longest) is var before && SilentAfter.Count(ms => ms > longest) is var after &&
        (before + after >= MinStops && before + after >= Runs || Runs > 0 && before == Runs && after == Runs);

    /// <summary>With fewer pauses nobody knows that they are always the same.</summary>
    private const int EnoughEvenPauses = 5;
    /// <summary>In percent of the shortest pause.</summary>
    private const int EvenSpread = 125;
    /// <summary>A timer with even pauses would have come again in a silence of so many of them.</summary>
    private const int EvenSilence = 2;
    /// <summary>A few times with the same short pause, and then nothing, though the creature is still in sight: steps of a list. A shorter silence proves it than for pauses which are different.</summary>
    private bool IsShortSeries => Intervals.Count >= EnoughEvenPauses && Intervals.Max() * 100L <= Intervals.Min() * (long)EvenSpread &&
        SilentAfter.Count(ms => ms > Intervals.Max() * EvenSilence) is >= MinStops and var ended && ended * 2 >= Runs;
    public int LongestSilence => SilentBefore.Concat(SilentAfter).DefaultIfEmpty().Max();

    /// <summary>With fewer creatures it can be a part of a scene.</summary>
    private const int BuffedUnits = 3;
    /// <summary>Each of them casts a long buff on itself, and not again before it is over. Nor were they without it for long.</summary>
    public bool IsOwnBuff(int durationMs) => Units.Count >= BuffedUnits && OnSelf == Count && Intervals.All(pause => pause >= durationMs / 2) &&
        SilentBefore.Count(ms => ms > durationMs) * 2 <= Units.Count;

    /// <summary>How long it kept the aura of each of its casts, when something ended it, in milliseconds.</summary>
    internal List<int> AuraKept { get; } = [];
    /// <summary>In percent of the pauses between the casts.</summary>
    private const int UntilNextCast = 95;
    /// <summary>It has the aura all the time: no timer of a script casts it.</summary>
    public bool OnlyRenewsItsAura(IDbcSpellService spells, uint spell) => OnSelf == Count && Intervals.Count > 0 && AuraEnds == null && !IsShownAgain && spells.IsOnlyEndlessAura(spell);

    private const int EnoughRenewals = 4;
    /// <summary>In milliseconds: the server itself renews some auras every few seconds.</summary>
    private const int ServerRenews = 10_000;
    /// <summary>In percent of the shortest pause: the longest one of a timer which only shows an effect again.</summary>
    private const int RenewalSpread = 200;
    /// <summary>It never loses the endless aura, and still casts it with the same pause again and again: a timer does that to show the effect of the cast.</summary>
    public bool IsShownAgain => ReplacesItsAura && Intervals.Count >= EnoughRenewals && Intervals.Min() >= ServerRenews && Intervals.Max() * 100L <= Intervals.Min() * (long)RenewalSpread;

    /// <summary>The aura goes away only when the next cast brings it again.</summary>
    public bool ReplacesItsAura => AuraKept.Count == 0 || Intervals.Count > 0 && Amounts.IsAtLeast(CombatTimes.Median(AuraKept), CombatTimes.Median(Intervals), UntilNextCast);
    private const int EnoughEnds = 2;
    /// <summary>In percent of the casts. (the last one can still go on)</summary>
    private const int MostEnd = 60;
    /// <summary>A script ends the endless aura of the spell so long after its cast. null = nothing ends it</summary>
    public TimeRange? AuraEnds => OnSelf == Count && AuraKept.Count >= EnoughEnds && Amounts.IsAtLeast(AuraKept.Count, Count, MostEnd) ? TimeRange.Of(AuraKept) : null;

    /// <summary>How many of the casts are on somebody who is no creature.</summary>
    public int OnPlayers { get; internal set; }

    /// <summary>null = itself</summary>
    public uint? MostFrequentTarget => TargetEntries.Count > 0 && TargetEntries.Values.Sum() > OnSelf ? TargetEntries.MaxBy(t => t.Value).Key : null;

    /// <summary>One of so many can be far away only because nobody saw where it went.</summary>
    private const int StrayTargets = 10;
    /// <summary>To the targets of each entry.</summary>
    private readonly Dictionary<uint, List<float>> yardsTo = [];
    /// <summary>How far away the most frequent target was, without the few farthest ones. null = not known.</summary>
    public float? TargetYards => MostFrequentTarget is { } target && yardsTo.TryGetValue(target, out var yards) ? yards.Order().ElementAt(yards.Count - 1 - yards.Count / StrayTargets) : null;

    private const int EnoughApproaches = 5;
    /// <summary>In percent of the casts right after a walk: the others were seen too late, or the creature was there already.</summary>
    private const int MostApproaches = 60;
    /// <summary>To both sides.</summary>
    private const float SameApproachYards = 0.5f;

    /// <summary>How far away the target was when the creature had just come there.</summary>
    internal List<float> YardsAtArrival { get; } = [];

    /// <summary>It goes always so near to its target before it casts. null = it casts where it is</summary>
    public float? ApproachYards => YardsAtArrival.Count >= EnoughApproaches && YardsAtArrival.Order().ElementAt(YardsAtArrival.Count / 2) is var usual
        && Amounts.IsAtLeast(YardsAtArrival.Count(yards => Math.Abs(yards - usual) <= SameApproachYards), YardsAtArrival.Count, MostApproaches) ? usual : null;

    /// <summary>Fewer casts, or different targets, can be one target which was gone.</summary>
    private const int EnoughTargets = 3;

    private readonly Dictionary<(string Unit, uint TargetEntry), CountedTargets> targetsOf = new();

    private sealed class CountedTargets
    {
        public readonly HashSet<string> Guids = new();
        public int Casts;
    }

    /// <param name="unit">the caster</param>
    /// <param name="target">another creature</param>
    /// <param name="targetEntry">its entry</param>
    /// <param name="yards">how far away it was, null = not known</param>
    internal void AddTarget(string unit, string target, uint targetEntry, float? yards = null)
    {
        if (yards is { } away)
            (yardsTo.TryGetValue(targetEntry, out var known) ? known : yardsTo[targetEntry] = []).Add(away);
        TargetEntries[targetEntry] = TargetEntries.GetValueOrDefault(targetEntry) + 1;
        if (!targetsOf.TryGetValue((unit, targetEntry), out var own))
            own = targetsOf[(unit, targetEntry)] = new CountedTargets();
        own.Guids.Add(target);
        own.Casts++;
    }

    /// <summary>The creatures cast it on one and then on another one of the most frequent target: the closest one would be always the same.</summary>
    /// <param name="stands">the unit does not walk to another target</param>
    public bool TakesAnyTarget(Func<string, bool> stands)
    {
        if (MostFrequentTarget is not { } target)
            return false;
        var often = targetsOf.Where(t => t.Key.TargetEntry == target && t.Value.Casts >= EnoughTargets && stands(t.Key.Unit)).Select(t => t.Value).ToList();
        return often.Count > 0 && often.Count(t => t.Guids.Count >= EnoughTargets) * 2 > often.Count;
    }
}
