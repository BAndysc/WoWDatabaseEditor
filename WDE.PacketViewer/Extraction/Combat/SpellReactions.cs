using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Who cast the spell which hits a creature.</summary>
public enum HitSource
{
    Creature,
    Player,
    /// <summary>A player who clicked the creature.</summary>
    Click,
    /// <summary>An item which a player used on the creature.</summary>
    Item
}

/// <summary>A creature casts it because a spell of somebody else hit it, and not by a timer.</summary>
/// <param name="Spell">what it casts</param>
/// <param name="To">what hit it before, each time</param>
/// <param name="After">how long after that, the first time</param>
/// <param name="Count">how many of the hits it answered</param>
/// <param name="Source">who cast the spell which hits it</param>
/// <param name="Hits">how many hits there were</param>
/// <param name="Casts">how many times it was cast, more than the answers = it goes on with it after a hit</param>
public readonly record struct SpellReaction(uint Spell, uint To, TimeRange After, int Count, HitSource Source, int Hits = 0, int Casts = 0)
{
    /// <summary>When it comes: "2 s after 5 (Bolt) of another creature hits it".</summary>
    /// <param name="to">the name of the spell which hits</param>
    public string Describe(string to) => SinceLaunch is { } launch ? $"{launch} after {Caster} casts {to} on it (where that one was is not known, so neither is how long the missile flew)"
        : After.Max <= AtOnceMs ? $"at once when {to} of {Caster} hits it" : $"{After} after {to} of {Caster} hits it";
    /// <summary>In milliseconds.</summary>
    private const int AtOnceMs = 500;

    /// <summary>Null = known since the hit. The caster was somewhere else than the client was told, e.g. on something which flies: then only the time since its cast is right, and After is empty.</summary>
    public TimeRange? SinceLaunch { get; init; }

    /// <summary>One of them sets off the next one: an event which answers the spell with itself never ends.</summary>
    public bool IsChain => Spell == To;
    public bool ByClick => Source == HitSource.Click;
    public string Caster => Source switch
    {
        HitSource.Click => "the player who clicks it",
        HitSource.Player => "the player",
        HitSource.Item => "the player who uses an item",
        _ => "another creature"
    };
    /// <summary>How many casts had no such hit before.</summary>
    public int Unexplained { get; init; }
    /// <summary>About the casts without a hit, empty = there are none.</summary>
    public string UnexplainedNote => Unexplained == 0 ? "" : $". No such hit was seen before {Unexplained} more of the casts: probably who does it was out of sight then";
    /// <summary>About the hits without a cast, empty = there are few.</summary>
    public string UnansweredNote => Count * 3 >= Hits * 2 || Hits - Count is not (> 0 and var others) ? ""
        : $". The other {others} hits had no answer, the draft answers all of them: perhaps it needs a condition or a cooldown, e.g. what the last hit made is still there";
    public bool GoesOn => Casts > Count + Count / RareAgain;

    /// <summary>One of so many answers can have another cast after it: a hit which was not seen.</summary>
    private const int RareAgain = 10;
}

/// <summary>Finds the reactions of the creatures of one entry. The events have to come in the order of time.</summary>
internal sealed class SpellReactions
{
    /// <summary>From the hit to the answer.</summary>
    private const int AnswerMs = 5000;
    /// <summary>Of the answers which always take about the same time.</summary>
    private const int ExactAnswerMs = 3000;
    /// <summary>An event of a script takes always about the same time, a timer of a fight does not.</summary>
    private const int MaxSpreadMs = 1000;
    /// <summary>It can do it more than once, e.g. while it eats.</summary>
    private const int AgainMs = 8000;
    /// <summary>Two times can be an accident.</summary>
    private const int MinCount = 3;
    /// <summary>With so many answers the time can be any: a script waits for a random time.</summary>
    private const int ManyAnswers = 10;
    /// <summary>In percent of the casts: the hit before the others was not seen.</summary>
    private const int MostAnswers = 95;
    /// <summary>When every single hit is answered, so many casts of 100 are enough: the ones who hit it before the others were out of sight.</summary>
    private const int MostAnswersToAllHits = 80;
    /// <summary>When the hits come more often, everything comes soon after one.</summary>
    private const int MaxHitsOfAnswer = 3;
    /// <summary>The same spell again so soon is one hit of many.</summary>
    private const int SameHitMs = 500;

    private const int EarlyMs = 500;
    /// <summary>The time of a hit is calculated from the last places which the client was told, so one of so many can be wrong.</summary>
    private const int EarlyOf = 5;

    /// <summary>A player rarely clicks a creature, so what follows is no accident.</summary>
    private const int MinCountOfClicks = 1;
    /// <summary>A player casts all the time: only what comes in the same moment is an answer, and more than once.</summary>
    private const int MinCountOfPlayers = 2;
    private const int SameMomentMs = 100;

    /// <summary>With an item once is enough, but only right after the hit.</summary>
    private const int MinCountOfItems = 1;
    private const int AnswerToItemMs = 500;

    /// <summary>It casts all the time, but always after a new hit: two timers would not keep the same step.</summary>
    private const int MinSteps = 5;
    private const int MinStepsOfPlayers = 3;
    private const int MaxStepSpreadMs = 250;

    private readonly record struct Pair(uint Spell, uint To)
    {
        public bool IsSame => Spell == To;
    }

    /// <summary>What a creature cast after a hit, and when it did it last.</summary>
    private readonly record struct Chain(Pair Pair, long LastMs);

    /// <summary>When the spell was cast, and when its missile arrives.</summary>
    private readonly record struct Hit(long LaunchMs, long ArrivalMs);

    private sealed class Creature
    {
        public readonly Dictionary<uint, Hit> Hits = new();
        public readonly List<Chain> Chains = new();
        /// <summary>When it cast each spell the last time.</summary>
        public readonly Dictionary<uint, long> Casts = new();
        /// <summary>All times when each spell hit it, and when it cast each one.</summary>
        public readonly Dictionary<uint, List<long>> HitTimes = new(), CastTimes = new();
    }

    private sealed class Answers
    {
        /// <summary>From the hits to the first casts.</summary>
        public readonly List<int> FirstMs = new();
        /// <summary>The same, from the casts of the spells which hit.</summary>
        public readonly List<int> SinceLaunchMs = new();
        /// <summary>How many of them came before the missile could be there.</summary>
        public int Early;
        /// <summary>With the ones after the first.</summary>
        public int Casts;
        /// <summary>From the last hit to the cast, only when there was no other cast since that hit.</summary>
        public readonly List<int> StepsMs = new();
    }

    private readonly Dictionary<string, Creature> creatures = new();
    private readonly Dictionary<uint, int> hits = new();
    /// <summary>All spells which hit them at least once.</summary>
    private readonly HashSet<uint> noted = new();
    private readonly Dictionary<uint, int> casts = new();
    /// <summary>Of the spells which creatures don't cast.</summary>
    private readonly Dictionary<uint, HitSource> sources = new();
    private readonly Dictionary<Pair, Answers> answers = new();
    /// <summary>The items whose missiles fly for a time which nobody knows: the longest it can be.</summary>
    private readonly Dictionary<uint, long> unknownFlights = new();

    /// <summary>The spell of a player who clicked it.</summary>
    public void AddClick(string guid, uint spell, long timeMs)
    {
        sources[spell] = HitSource.Click;
        AddHit(guid, spell, timeMs);
    }

    /// <summary>The spell of an item which a player used.</summary>
    /// <param name="guid">of the creature</param>
    /// <param name="spell">of the item</param>
    /// <param name="launchMs">when it was cast</param>
    /// <param name="flightMs">of its missile, null = unknown</param>
    /// <param name="longestFlightMs">over the whole range of the spell</param>
    public void AddItem(string guid, uint spell, long launchMs, long? flightMs, long longestFlightMs)
    {
        sources[spell] = HitSource.Item;
        if (flightMs == null)
            unknownFlights[spell] = longestFlightMs;
        AddHit(guid, spell, launchMs, flightMs ?? 0);
    }

    /// <summary>A spell of a player hit it, or will hit it when its missile arrives.</summary>
    public void AddHitOfPlayer(string guid, uint spell, long launchMs, long flightMs = 0)
    {
        sources.TryAdd(spell, HitSource.Player);
        AddHit(guid, spell, launchMs, flightMs);
    }

    /// <summary>A spell of another creature hit it, or will hit it when its missile arrives.</summary>
    public void AddHit(string guid, uint spell, long launchMs, long flightMs = 0)
    {
        var hit = new Hit(launchMs, launchMs + flightMs);
        if (!creatures.TryGetValue(guid, out var creature))
            creature = creatures[guid] = new Creature();
        if (creature.Hits.TryGetValue(spell, out var last) && hit.ArrivalMs - last.ArrivalMs <= SameHitMs)
            return;
        creature.Hits[spell] = hit;
        AddTime(creature.HitTimes, spell, hit.ArrivalMs);
        creature.Chains.RemoveAll(c => c.Pair.To == spell);
        hits[spell] = hits.GetValueOrDefault(spell) + 1;
    }

    /// <summary>The spells of other creatures which hit it in that moment.</summary>
    public IEnumerable<uint> HitsAt(string guid, long timeMs) => !creatures.TryGetValue(guid, out var creature) ? []
        : creature.Hits.Where(h => Math.Abs(timeMs - h.Value.ArrivalMs) <= SameMomentMs && !sources.ContainsKey(h.Key)).Select(h => h.Key);

    /// <summary>The spells of players which hit it in that moment.</summary>
    public IEnumerable<uint> HitsOfPlayersAt(string guid, long timeMs) => !creatures.TryGetValue(guid, out var creature) ? []
        : creature.Hits.Where(h => Math.Abs(timeMs - h.Value.ArrivalMs) <= SameMomentMs && sources.ContainsKey(h.Key)).Select(h => h.Key);

    public int CountOfHits(uint spell) => hits.GetValueOrDefault(spell);

    /// <summary>A spell of anybody hit one of them, nothing tells if it is the reason of something.</summary>
    public void Note(uint spell) => noted.Add(spell);

    /// <summary>The spell hit one of them.</summary>
    public bool WasHitBy(uint spell) => noted.Contains(spell) || hits.ContainsKey(spell);

    /// <summary>It cast a spell on its own.</summary>
    public void AddCast(string guid, uint spell, long timeMs)
    {
        casts[spell] = casts.GetValueOrDefault(spell) + 1;
        if (!creatures.TryGetValue(guid, out var creature))
            creature = creatures[guid] = new Creature();
        // what it does all the time comes after every hit, too
        var hasCast = creature.Casts.TryGetValue(spell, out var lastMs);
        var isGoingOn = hasCast && timeMs - lastMs <= AgainMs;
        creature.Casts[spell] = timeMs;
        AddTime(creature.CastTimes, spell, timeMs);
        foreach (var (to, (launchMs, hitMs)) in creature.Hits)
        {
            var pair = new Pair(spell, to);
            var index = creature.Chains.FindIndex(c => c.Pair == pair);
            if (index == -1 ? timeMs - hitMs > AnswerMs : timeMs - creature.Chains[index].LastMs > AgainMs)
                continue;
            if (!answers.TryGetValue(pair, out var known))
                known = answers[pair] = new Answers();
            known.Casts++;
            if (lastMs < launchMs || !hasCast)
                known.StepsMs.Add((int)Math.Max(0, timeMs - hitMs));
            if (index != -1)
                creature.Chains[index] = new Chain(pair, timeMs);
            else
            {
                if (!isGoingOn)
                {
                    known.FirstMs.Add((int)Math.Max(0, timeMs - hitMs));
                    known.SinceLaunchMs.Add((int)(timeMs - launchMs));
                    if (timeMs < hitMs - EarlyMs)
                        known.Early++;
                }
                creature.Chains.Add(new Chain(pair, timeMs));
            }
        }
    }

    private static void AddTime(Dictionary<uint, List<long>> times, uint spell, long timeMs)
    {
        if (!times.TryGetValue(spell, out var ofSpell))
            ofSpell = times[spell] = new List<long>();
        ofSpell.Add(timeMs);
    }

    /// <summary>The spells which are never cast without such a hit before, and which most of these hits make it cast.</summary>
    public IEnumerable<SpellReaction> Find()
    {
        foreach (var ofSpell in answers.Where(a => Amounts.IsAtLeast(a.Value.Casts, casts[a.Key.Spell], IsAnswerToAll(a.Key, a.Value) ? MostAnswersToAllHits : MostAnswers)).GroupBy(a => a.Key.Spell))
        {
            SpellReaction? best = null;
            foreach (var (pair, known) in ofSpell)
                if (known.Early * EarlyOf > known.FirstMs.Count)
                {
                    if (best == null && IsAfterMost(pair, known))
                        best = new SpellReaction(pair.Spell, pair.To, default, known.FirstMs.Count, SourceOf(pair), hits[pair.To], known.Casts) { SinceLaunch = TimeRange.Of(known.SinceLaunchMs) };
                }
                else if (IsAfterMost(pair, known) && TimeRange.Of(known.FirstMs) is { } anyTime && (best == null || anyTime.Max < best.Value.After.Max))
                    best = new SpellReaction(pair.Spell, pair.To, anyTime, known.FirstMs.Count, SourceOf(pair), hits[pair.To], known.Casts);
                else if (known.Casts == casts[pair.Spell] && known.FirstMs.Count >= MinCountOf(SourceOf(pair))
                    && (known.FirstMs.Count * 3 >= hits[pair.To] * 2 || IsAlwaysInTheSameMoment(pair, known)) && TimeRange.Of(known.FirstMs) is { } after &&
                    after.Max <= LongestAnswerTo(pair) && after.Max - after.Min <= MaxSpreadMs + unknownFlights.GetValueOrDefault(pair.To) && (best == null || after.Max < best.Value.After.Max))
                    best = new SpellReaction(pair.Spell, pair.To, unknownFlights.ContainsKey(pair.To) ? default : after, known.FirstMs.Count, SourceOf(pair), hits[pair.To], known.Casts)
                        { SinceLaunch = unknownFlights.ContainsKey(pair.To) ? after : null };
                else if (StepOf(pair, known) is { } step && (best == null || step.Max < best.Value.After.Max))
                    best = new SpellReaction(pair.Spell, pair.To, step, casts[pair.Spell], SourceOf(pair), hits[pair.To], casts[pair.Spell]);
            if (best is { } reaction)
                yield return reaction with { Unexplained = Math.Max(0, casts[reaction.Spell] - reaction.Casts) };
        }
    }

    /// <summary>In percent of the casts: the hits before the others were not seen. When every hit had its cast, more can have been out of sight.</summary>
    private const int MostInTheMoment = 75, MostInTheMomentOfAll = 60;

    /// <summary>One or several spells of other creatures make it cast the same one in the moment when they hit it, e.g. whatever is thrown at it.</summary>
    /// <param name="spell">which it casts, when <see cref="Find"/> does not know why</param>
    public IReadOnlyList<SpellReaction> FindInTheMoment(uint spell)
    {
        var answered = new Dictionary<uint, int>();
        foreach (var creature in creatures.Values)
            if (creature.CastTimes.TryGetValue(spell, out var times))
                foreach (var time in times)
                    if (creature.HitTimes.Where(h => h.Key != spell && !sources.ContainsKey(h.Key)).Select(h => (To: h.Key, Ms: h.Value.Min(hit => Math.Abs(hit - time)))).DefaultIfEmpty().MinBy(h => h.Ms)
                        is { To: > 0, Ms: <= EarlyMs } closest)
                        answered[closest.To] = answered.GetValueOrDefault(closest.To) + 1;
        List<SpellReaction> found = [.. answered.Where(a => a.Value >= MinSteps && a.Value * 3 >= hits[a.Key] * 2).OrderBy(a => a.Key)
            .Select(a => new SpellReaction(spell, a.Key, default, a.Value, HitSource.Creature, Math.Max(hits[a.Key], a.Value), a.Value))];
        var isAnswerToAll = found.TrueForAll(f => f.Count >= f.Hits) && found.Sum(f => f.Count) >= ManyAnswers;
        return found.Count > 0 && Amounts.IsAtLeast(found.Sum(f => f.Count), casts[spell], isAnswerToAll ? MostInTheMomentOfAll : MostInTheMoment) ? found : [];
    }

    /// <summary>Each cast came with a hit: no timer does that, also when some of the hits had no cast, e.g. because of a condition.</summary>
    private bool IsAlwaysInTheSameMoment(Pair pair, Answers known) => SourceOf(pair) == HitSource.Creature && !pair.IsSame && known.FirstMs.Count >= MinSteps &&
        known.FirstMs.Max() <= SameMomentMs && known.FirstMs.Count * MaxHitsOfAnswer >= hits[pair.To];

    /// <summary>Many hits, and each of them had its cast soon after it: no timer does that.</summary>
    private bool IsAnswerToAll(Pair pair, Answers known) => SourceOf(pair) == HitSource.Creature && !pair.IsSame && known.FirstMs.Count >= ManyAnswers &&
        known.FirstMs.Count == hits[pair.To] && known.FirstMs.Max() <= ExactAnswerMs;

    /// <summary>What each creature casts exactly once after each of its answers, and never else.</summary>
    /// <param name="spellsOfAnswers">the answers</param>
    /// <param name="others">the spells which can be their steps</param>
    public IReadOnlyList<SpellStep> StepsAfter(IEnumerable<uint> spellsOfAnswers, IReadOnlyCollection<uint> others)
    {
        var result = new List<SpellStep>();
        var answers = spellsOfAnswers.ToList();
        foreach (var spell in others)
        {
            SpellStep? best = null;
            foreach (var answer in answers)
                if ((WaitsBetween(answer, spell) ?? LaterWaits(answer, spell)) is { Count: >= MinCount } waits && TimeRange.Of(waits) is { } after && (best is not { } other || after.Max < other.After.Max))
                    best = new SpellStep(spell, answer, after, waits.Count);
            if (best is { } step)
                result.Add(step);
        }
        return result;
    }

    /// <summary>Such a long wait has to be exact.</summary>
    private const int LaterMs = 10000;

    private List<int>? LaterWaits(uint first, uint then) => WaitsAfterLast(first, then, LaterMs) is { Count: > 0 } waits && waits.Max() - waits.Min() <= SameWait ? waits : null;

    private const int SoonMs = 3000;
    /// <summary>In milliseconds: other timers would differ more from it.</summary>
    private const int SameWait = 700;
    private const int MinSameWaits = 2;

    /// <summary>What comes only soon after one of the first spells, always with the same wait, but not after each of them: e.g. what it finds after it dug.</summary>
    /// <param name="firsts">the spells which begin it</param>
    /// <param name="others">the spells which can be their steps</param>
    public IReadOnlyList<SpellStep> StepsAfterSome(IReadOnlyCollection<uint> firsts, IEnumerable<uint> others)
    {
        var result = new List<SpellStep>();
        foreach (var spell in others)
            foreach (var first in firsts)
                if (WaitsAfterLast(first, spell, SoonMs) is { Count: >= MinSameWaits } waits && TimeRange.Of(waits) is { } after && after.Max - after.Min <= SameWait)
                {
                    result.Add(new SpellStep(spell, first, after, waits.Count));
                    break;
                }
        return result;
    }

    /// <returns>null = there is a cast without the first one soon before it</returns>
    private List<int>? WaitsAfterLast(uint first, uint then, int longestMs)
    {
        var waits = new List<int>();
        foreach (var creature in creatures.Values)
        {
            if (!creature.CastTimes.TryGetValue(then, out var steps))
                continue;
            if (!creature.CastTimes.TryGetValue(first, out var begun))
                return null;
            foreach (var step in steps)
            {
                var last = begun.FindLastIndex(time => time <= step);
                if (last == -1 || step - begun[last] > longestMs)
                    return null;
                waits.Add((int)(step - begun[last]));
            }
        }
        return waits;
    }

    /// <returns>null = there is a cast without the first one before it</returns>
    private List<int>? WaitsBetween(uint first, uint then)
    {
        var waits = new List<int>();
        foreach (var creature in creatures.Values)
        {
            if (!creature.CastTimes.TryGetValue(then, out var steps))
                continue;
            if (!creature.CastTimes.TryGetValue(first, out var answered) || answered.Count < steps.Count)
                return null;
            for (int i = 0; i < steps.Count; ++i)
            {
                var wait = steps[i] - answered[i];
                if (wait is < 0 or > AnswerMs)
                    return null;
                waits.Add((int)wait);
            }
        }
        return waits;
    }

    private HitSource SourceOf(Pair pair) => sources.GetValueOrDefault(pair.To, HitSource.Creature);

    private long LongestAnswerTo(Pair pair) => SourceOf(pair) switch
    {
        HitSource.Player => SameMomentMs,
        HitSource.Item => AnswerToItemMs + unknownFlights.GetValueOrDefault(pair.To),
        _ => ExactAnswerMs
    };

    /// <summary>From each hit to its own cast, when that is always the same time.</summary>
    private TimeRange? StepOf(Pair pair, Answers known)
    {
        var sinceLast = IsInStep(pair, known) ? TimeRange.Of(known.StepsMs) : null;
        // the more exact one is right
        return InTheSameOrder(pair) is { } inOrder && (sinceLast is not { } step || inOrder.Length < step.Length) ? inOrder : sinceLast;
    }

    /// <summary>Every cast came after its own hit, and always after the same time.</summary>
    private bool IsInStep(Pair pair, Answers known)
    {
        var isOfPlayer = SourceOf(pair) != HitSource.Creature;
        return known.StepsMs.Count == casts[pair.Spell] && known.StepsMs.Count >= (isOfPlayer ? MinStepsOfPlayers : MinSteps) && known.StepsMs.Count * 3 >= hits[pair.To] * 2 &&
               known.StepsMs.Max() - known.StepsMs.Min() <= MaxStepSpreadMs && known.StepsMs.Max() <= (isOfPlayer ? SameMomentMs : ExactAnswerMs);
    }

    /// <summary>The next hit comes before the answer to the last one: each creature casts as often as it is hit, and each cast comes the same time after its own hit.</summary>
    /// <returns>null = no answers</returns>
    private TimeRange? InTheSameOrder(Pair pair)
    {
        if (SourceOf(pair) != HitSource.Creature || pair.IsSame || casts[pair.Spell] < MinSteps || casts[pair.Spell] * 3 < hits[pair.To] * 2)
            return null;
        long min = long.MaxValue, max = long.MinValue;
        foreach (var creature in creatures.Values)
        {
            if (!creature.CastTimes.TryGetValue(pair.Spell, out var answered))
                continue;
            // (it can leave before the last answer)
            if (!creature.HitTimes.TryGetValue(pair.To, out var hitBy) || hitBy.Count - answered.Count is not (0 or 1))
                return null;
            for (int i = 0; i < answered.Count; ++i)
            {
                var delay = answered[i] - hitBy[i];
                (min, max) = (Math.Min(min, delay), Math.Max(max, delay));
            }
        }
        return min >= 0 && max <= ExactAnswerMs && max - min <= MaxStepSpreadMs ? new TimeRange((int)min, (int)max) : null;
    }

    private static int MinCountOf(HitSource source) => source switch
    {
        HitSource.Click => MinCountOfClicks,
        HitSource.Player => MinCountOfPlayers,
        HitSource.Item => MinCountOfItems,
        _ => MinCount
    };

    private bool IsAfterMost(Pair pair, Answers known) => SourceOf(pair) is not (HitSource.Player or HitSource.Item) && known.FirstMs.Count >= ManyAnswers && known.FirstMs.Count * MaxHitsOfAnswer >= hits[pair.To];
}
