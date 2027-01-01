using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>When a creature casts and speaks in a fight, estimated from what was seen in a few of them.</summary>
public static class CombatTimes
{
    /// <summary>So many tell the shortest and the longest time.</summary>
    public const int EnoughSamples = 3;
    /// <summary>With so many samples the extreme ones are left out.</summary>
    public const int ManySamples = 5;
    /// <summary>The part of the shortest time which can be guessed to be too long.</summary>
    private const int MaxUnseen = 3;
    /// <summary>One of so many can be wrong.</summary>
    private const int OutliersOf = 10;
    /// <summary>In percent of the others.</summary>
    private const int NearlyAsLong = 85;
    /// <summary>In percent of the way from the shortest time to the middle one: twice as far, and a quarter more for few samples.</summary>
    private const int MostlyWithin = 250;
    /// <summary>Of a spell which was seen once per fight: half of the spells in curated scripts repeat within these.</summary>
    public const int UsualRepeatMin = 9000, UsualRepeatMax = 20000;
    /// <summary>A fight which went on so long without another cast: the spell is cast once.</summary>
    private const int SurelyOnce = 60000;
    /// <summary>A longer aura is rather there all the time.</summary>
    private const int LongestAura = 120000;
    /// <summary>The first cast comes so many of the usual pauses after the start of the fight.</summary>
    private const int MuchLater = 3;
    private const int ShortestRepeat = 1000;

    /// <summary>From the start of a fight to the first cast.</summary>
    /// <param name="seen">all casts of the spell</param>
    /// <param name="likeThis">the scripts of other creatures with it, null = there are none</param>
    public static TimeRange First(CombatObservation seen, List<CombatSpell>? likeThis)
    {
        if (seen.First.Count == 0)
            return likeThis != null ? new TimeRange(Median(likeThis.Select(p => p.FirstMin)), Median(likeThis.Select(p => p.FirstMax))) : new TimeRange(0, UsualRepeatMin);
        var (min, max) = Range(seen.First);
        if (seen.First.Count >= EnoughSamples)
            return new TimeRange(min, max);
        return likeThis != null
            ? new TimeRange(Math.Min(min, Median(likeThis.Select(p => p.FirstMin))), Math.Max(max, Median(likeThis.Select(p => p.FirstMax))))
            : Wider(min, max);
    }

    /// <summary>No timer of a script draws from such a range.</summary>
    public static bool IsAnyTime(TimeRange first) => first.Max > SurelyOnce && first.Max > first.Min * AnyTimeSpread;
    private const int AnyTimeSpread = 10;

    /// <summary>The beginning of a range which is too wide.</summary>
    public static TimeRange Early(TimeRange first) => new(first.Min, first.Min + UsualRepeatMax);

    /// <returns>The pauses, from 0 to 0 = only once in a fight.</returns>
    /// <param name="seen">all casts of the spell</param>
    /// <param name="likeThis">the scripts of other creatures with it, null = there are none</param>
    /// <param name="cast">what makes the creature cast</param>
    /// <param name="notes">gets what the author of the script should know</param>
    /// <param name="name">of the spell in the notes</param>
    public static TimeRange Repeats(CombatObservation seen, List<CombatSpell>? likeThis, CombatCast cast, List<string> notes, string name)
    {
        if (cast is CombatCast.Aggro or CombatCast.Death or CombatCast.Spawn)
            return default;
        var (min, max) = EstimateRepeats(seen, likeThis, cast, notes, name);
        return new TimeRange(max > 0 ? Math.Max(min, ShortestRepeat) : min, max);
    }

    private static TimeRange EstimateRepeats(CombatObservation seen, List<CombatSpell>? likeThis, CombatCast cast, List<string> notes, string name)
    {
        var (min, max) = seen.Repeat.Count > 0 ? Range(seen.Repeat) : default;
        if (seen.Repeat.Count >= EnoughSamples)
            return new TimeRange(min, max);
        if (seen.IsOncePerFight)
            return default;
        if (IsRegular(seen.Repeat))
        {
            AddFewSamples(name, seen, notes);
            return new TimeRange(min, max);
        }
        // on itself it is not cast again while the aura is still there
        var aura = seen.OnSelf > seen.OnOthers || seen.IsBuffAround ? Math.Min(seen.DurationMs, LongestAura) : 0;
        if (likeThis != null)
        {
            var (likeMin, likeMax) = (Median(likeThis.Select(p => p.RepeatMin)), Median(likeThis.Select(p => p.RepeatMax)));
            if (likeMax == 0)
                return Wider(min, max);
            if (seen.Repeat.Count > 0)
            {
                AddFewSamples(name, seen, notes);
                // (their timer would have come at least twice in the shortest pause: it is another one)
                return TimerComparison.IsNeverRepeated(min, likeMax) ? UntilSilence(Wider(min, max), seen) : new TimeRange(Math.Min(min, likeMin), Math.Max(max, likeMax));
            }
            // the others cast it more often than this creature, which had time for it before its first one
            var isRarer = cast is CombatCast.Timed or CombatCast.Range && seen.First.Count > 0 && seen.First.Min() > MuchLater * likeMax;
            if ((likeMin >= aura || likeThis.TrueForAll(p => p.NeedsNoAura)) && !isRarer && !TimerComparison.IsNeverRepeated(seen.LongestWithout, likeMax))
            {
                notes.Add($"{name}: no second cast in a fight was seen, the repeat time is the one of the other scripts");
                // the longest pause is at least as long as what was seen without a second cast
                if (!TimerComparison.IsOver(seen.LongestWithout, likeMax))
                    return new TimeRange(likeMin, likeMax);
                // (what it does all the time stops only while the enemy is out of its reach)
                return cast == CombatCast.Range || likeMin <= CombatPlanner.MainSpellMs ? new TimeRange(likeMin, Round(seen.LongestWithout, true))
                    : new TimeRange(Math.Max(likeMin, Round(seen.LongestWithout * 3 / 4, false)), Round(seen.LongestWithout * 5 / 4, true));
            }
        }
        if (seen.Repeat.Count > 0)
        {
            AddFewSamples(name, seen, notes);
            return UntilSilence(Wider(min, max), seen);
        }
        if (cast == CombatCast.LowHealth || seen.LongestWithout >= SurelyOnce)
            return default;
        notes.Add($"{name}: no second cast in a fight was seen, the repeat time is a guess");
        if (cast == CombatCast.Timed && seen.Health.Count > 0 && seen.Health.Max() <= CombatPlanner.LowHealthPct && !CombatPlanner.IsAtOneTime(seen))
            notes.Add(DraftQuestion.Of($"{name}: cast only at {(seen.Health.Min() == seen.Health.Max() ? "" : $"{seen.Health.Min():0.#} - ")}{seen.Health.Max():0.#}% health. " +
                "The draft has a timer, but perhaps the health starts it: a health event, or a scene"));
        // not before what was seen without it, and not while its aura is still there
        var from = Round(Math.Max(Math.Max(UsualRepeatMin, seen.LongestWithout), Math.Max(aura, Math.Min(seen.DurationMs, SurelyOnce))), true);
        return new TimeRange(from, Math.Max(UsualRepeatMax, from * 3 / 2));
    }

    /// <summary>Two long pauses which are nearly the same are no accident: the scripts of others can't tell it better.</summary>
    private static bool IsRegular(IReadOnlyCollection<int> pauses) => pauses.Count > 1 && pauses.Min() >= LeastRegular && (pauses.Max() - pauses.Min()) * 100L <= pauses.Min() * RegularSpread;
    /// <summary>In percent of the shortest pause.</summary>
    private const int RegularSpread = 5;
    private const int LeastRegular = 10000;

    private static void AddFewSamples(string name, CombatObservation seen, List<string> notes) =>
        notes.Add($"{name}: it was cast again in a fight only {seen.Repeat.Count.Times()}, after {string.Join(" and ", seen.Repeat.Order().Select(r => r.Seconds()))}: the repeat time is not sure");

    /// <summary>One or two samples: the real times go on by a quarter to both sides.</summary>
    private static TimeRange Wider(int min, int max) => new(Round(min * 3 / 4, false), Round(max * 5 / 4, true));

    /// <summary>So many times longer it is another phase of the fight, and no pause.</summary>
    private const int StoppedAfter = 3, StoppedAfterMs = 20000;

    /// <summary>With one or two samples a fight which went on without it tells of longer pauses, too.</summary>
    private static TimeRange UntilSilence(TimeRange repeat, CombatObservation seen) =>
        TimerComparison.IsOver(seen.LongestWhileCasting, repeat.Max) && seen.LongestWhileCasting <= Math.Min(StoppedAfterMs, StoppedAfter * repeat.Max) ? repeat with { Max = Round(seen.LongestWhileCasting, true) } : repeat;

    /// <param name="First">after the start of the fight</param>
    /// <param name="Repeat">the pauses</param>
    public readonly record struct LineTimes(TimeRange First, TimeRange Repeat);

    public static LineTimes TimesOf(LineTimer timer) =>
        new(timer.First.Count >= EnoughSamples ? Range(timer.First) : Wider(timer.First.Min(), timer.First.Max()), Range(timer.Pauses));

    private static TimeRange Range(IReadOnlyCollection<int> samples)
    {
        var sorted = samples.Order().ToList();
        // a busy creature casts later, but never earlier than its timer
        var tooEarly = sorted.Count / OutliersOf;
        var tooLate = sorted.Count >= ManySamples ? Math.Max(1, tooEarly) : 0;
        var (min, max) = (sorted[tooEarly], sorted[^(1 + tooLate)]);
        // (nearly as long as the others: it is one of them)
        if (sorted.Take(tooEarly).Where(ms => Amounts.IsAtLeast(ms, min, NearlyAsLong)).ToList() is [var shortest, ..])
            min = shortest;
        // evenly spread times end as far after the middle as they begin before it: the rest are casts which something held up
        if (sorted.Count >= OutliersOf)
            max = Math.Min(max, min + (Median(sorted) - min) * MostlyWithin / 100);
        // the shortest one of a few is not the shortest there is: evenly spread times go on that far on average
        var unseen = sorted.Count > 1 ? Math.Min((max - min) / (sorted.Count - 1), min / MaxUnseen) : 0;
        return new TimeRange(Round(min - unseen, false), Round(max, true));
    }

    private static int Round(int ms, bool up) => up ? TimeRounding.Up(ms) : TimeRounding.Down(ms);

    /// <summary>Without the shortest and the longest quarter.</summary>
    public static TimeRange Middle(IEnumerable<int> values)
    {
        var sorted = values.Order().ToList();
        return new TimeRange(sorted[sorted.Count / 4], sorted[^(1 + sorted.Count / 4)]);
    }

    public static int Median(IEnumerable<int> values)
    {
        var sorted = values.Order().ToList();
        return sorted[sorted.Count / 2];
    }
}
