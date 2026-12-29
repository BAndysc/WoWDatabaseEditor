using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using static WDE.PacketViewer.Extraction.Verification.VerificationLimits;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>Compares when a script casts a spell in fights with the times in the sniffs.</summary>
internal sealed class CastTimes(CreatureComparison comparison)
{
    private const int Always = CombatSpell.Always;
    /// <summary>One long fight alone is not enough: in it the creature can be unable to cast.</summary>
    private const int MaxOccasionsInFight = EnoughOccasions - 1;
    /// <summary>A creature which casts from there is always in the range.</summary>
    private const int LongRange = 30;
    /// <summary>What a creature does when it gets an enemy is seen even in a fight which is that short.</summary>
    private const int OpeningMs = 500;
    /// <summary>One hit rarely takes so much, in percent.</summary>
    private const int MuchHealth = 20;
    private const int EnoughHealth = 2;
    /// <summary>So many casts, all at less than half of the health: hard hits don't explain that.</summary>
    private const int ManyHealth = 5;
    /// <summary>Longer than a creature is stunned, or on its way to the enemy.</summary>
    private const int FarLaterMs = 10000, FarLaterTimes = 3;
    /// <summary>A fight also goes on without a cast when the creature is stunned, or can't reach its enemy.</summary>
    private const int ClearlyMore = 2;
    private const int FightsOfShooter = 3;

    private readonly ScriptedCreature script = comparison.Script;
    private readonly CombatRecord fights = comparison.Fights;
    private readonly long longestFightMs = comparison.Fights.Fights.Select(f => f.EndMs - f.SeenFromMs).DefaultIfEmpty().Max();

    // ---- what is wrong -----------------------------------------------------------------------------

    /// <summary>For the only cast of the script with the spell: several events would share the casts.</summary>
    public IEnumerable<CastProblem> Problems(ScriptedCast cast, CombatObservation seen)
    {
        if (cast.How is not { } how)
            return [];
        List<CastProblem> found = [.. ProblemsOf(cast, how, seen)];
        // (alone it is no reason to change a script)
        if (how.Cast == CombatCast.Timed && found.Count > 0 && !found.Exists(p => p.Fault.HasFlag(ScriptFaults.FirstTime)) &&
            seen.First.Count > 0 && seen.First.Min() is var earliest && TimerComparison.IsEarly(earliest, how.FirstMin))
            found.Add(new CastProblem(ScriptFaults.FirstTime, $"The first cast came a bit earlier, too, after {earliest.Seconds()}"));
        if (how is { Cast: CombatCast.Timed, RepeatMax: > 0 } && found.Exists(p => p.Fault == ScriptFaults.FirstTime) && !found.Exists(p => p.Fault.HasFlag(ScriptFaults.Repeat)) &&
            seen.Repeat.Count > 0 && seen.Repeat.Min() is var shortest && TimerComparison.IsEarly(shortest, how.RepeatMin))
            found.Add(new CastProblem(ScriptFaults.Repeat, $"The next casts came a bit earlier, too, after {shortest.Seconds()}"));
        if (how.Cast == CombatCast.Timed)
            found.AddRange(LaterToo(how, seen, [.. found]));
        return found;
    }

    /// <summary>One of both times is wrong, so the other one is looked at more closely.</summary>
    private static IEnumerable<CastProblem> LaterToo(CombatSpell how, CombatObservation seen, List<CastProblem> found)
    {
        var (first, repeat) = (found.Exists(p => p.Fault.HasFlag(ScriptFaults.FirstTime)), found.Exists(p => p.Fault.HasFlag(ScriptFaults.Repeat)));
        if (repeat && !first && seen.First.Count > 1 && TimerComparison.IsOver(seen.First.Min(), how.FirstMax))
            yield return new CastProblem(ScriptFaults.FirstTime, $"The first cast came later, too, after {TimeRange.Of(seen.First)}");
        if (first && !repeat && how.RepeatMax > 0 && seen.Repeat.Count(pause => TimerComparison.IsOver(pause, how.RepeatMax)) is > 1 and var late && late * 2 > seen.Repeat.Count)
            yield return new CastProblem(ScriptFaults.Repeat, $"The next casts came later, too: {late} of {seen.Repeat.Count}, after up to {seen.Repeat.Max().Seconds()}");
    }

    private IEnumerable<CastProblem> ProblemsOf(ScriptedCast cast, CombatSpell how, CombatObservation seen)
    {
        var problems = TooOften(cast, how) is { } often ? [new CastProblem(ScriptFaults.Chance, often)] : Enumerable.Empty<CastProblem>();
        problems = problems.Concat(how.Cast switch
        {
            CombatCast.Timed => FirstTimeProblems(cast, how, seen),
            CombatCast.Aggro => AggroProblems(seen),
            CombatCast.LowHealth => HealthProblems(cast, how, seen),
            CombatCast.HurtFriend => FriendHealthProblems(how, seen),
            CombatCast.Range => RangeProblems(cast, how, seen),
            _ => []
        });
        problems = problems.Concat(how.RepeatMax > 0 ? RepeatProblems(cast, how, seen) : OnceProblems(cast, how, seen));
        return cast.Chance != Always ? problems : problems.Concat(how.Cast switch
        {
            CombatCast.Aggro => FightsWithoutOpening(seen),
            CombatCast.Timed => FightsWithoutCast(how, seen),
            _ => []
        });
    }

    private IEnumerable<CastProblem> FirstTimeProblems(ScriptedCast cast, CombatSpell how, CombatObservation seen)
    {
        if (IsBeginningUnclear(seen))
            yield break;
        if (Compare(seen.First, new TimeRange(how.FirstMin, how.FirstMax)) is { } first)
        {
            yield return new CastProblem(ScriptFaults.FirstTime, $"The first cast: {first}");
            yield break;
        }
        if (cast.Chance == Always && seen.First.Count > 0 && seen.First.Min() > Math.Max(how.FirstMax * FarLaterTimes, how.FirstMax + FarLaterMs))
        {
            yield return new CastProblem(ScriptFaults.FirstTime, $"The first cast came only after {TimeRange.Of(seen.First)} ({seen.First.Count} seen), " +
                                                                 $"the timer says {new TimeRange(how.FirstMin, how.FirstMax)}: much too late, unless its enemy was out of reach all the time");
            yield break;
        }
        // (a few late ones alone can be a creature which was stunned)
        if (cast.Chance != Always || seen.First.Count(f => TimerComparison.IsOver(f, how.FirstMax)) is not (> 0 and var tooLate))
            yield break;
        var never = seen.WholeWithoutMs.Count(ms => TimerComparison.IsOver(ms, how.FirstMax));
        if (tooLate + never >= EnoughOccasions && tooLate + never > ClearlyMore * (seen.First.Count - tooLate))
            yield return new CastProblem(ScriptFaults.FirstTime, $"{tooLate} of {seen.First.Count} first casts came later, after up to {seen.First.Max().Seconds()}, " +
                                                                 $"and {never} fights went on long enough without one");
    }

    /// <summary>A single cast in the moment in which the client is told of the fight: that one can have begun before, e.g. together with others.</summary>
    private static bool IsBeginningUnclear(CombatObservation seen) => seen.First is [<= OpeningMs];

    /// <summary>Without a first time the event comes as soon as the enemy is in the range.</summary>
    private static IEnumerable<CastProblem> RangeProblems(ScriptedCast cast, CombatSpell how, CombatObservation seen)
    {
        if (how.RangeMin >= CombatPlanner.MeleeRange && seen.IsCastInMelee)
            yield return new CastProblem(ScriptFaults.Moment, $"{seen.InMelee} of {seen.OnOthers} casts came while it hit its victim with its weapon, and the event waits until that one is {how.RangeMin} yd away: rather a timer");
        if (cast.Chance == Always && how.RangeMin == 0 && seen.First.Count >= EnoughOccasions && seen.First.Min() > TimerComparison.LateMs)
            yield return new CastProblem(ScriptFaults.Moment, $"No fight began with it, the first casts came after {TimeRange.Of(seen.First)} ({seen.First.Count} seen), and an event of the range casts it as soon as the enemy is close: rather a timer");
    }

    private static IEnumerable<CastProblem> AggroProblems(CombatObservation seen)
    {
        if (seen.FirstSinceEnemy.Count(f => f > AggroMs) is > 0 and var late && late * 2 >= seen.First.Count)
            yield return new CastProblem(ScriptFaults.Moment, $"{late} of {seen.First.Count} first casts came later in the fight, after up to {seen.First.Max().Seconds()}: rather a timer");
    }

    private static IEnumerable<CastProblem> HealthProblems(ScriptedCast cast, CombatSpell how, CombatObservation seen)
    {
        if (IsAtMoreHealth(how, seen.HealthOfFirst))
            yield return new CastProblem(FaultOfHealth(seen), $"The first casts of {seen.HealthOfFirst.Count} fights were at more health, up to {seen.HealthOfFirst.Max():0}%");
        else if (seen.Health.Count(h => h > how.HealthPct + HealthTolerance) is > 0 and var healthy && Amounts.IsMoreThanThird(healthy, seen.Health.Count))
            yield return new CastProblem(FaultOfHealth(seen), $"{healthy} of {seen.Health.Count} casts were at more health, up to {seen.Health.Max():0}%");
        else if (seen.Health.Count >= ManyHealth && seen.Health.Max() is var highest && highest * 2 < how.HealthPct && how.HealthPct > CombatPlanner.NearDeathPct)
            yield return new CastProblem(ScriptFaults.Moment, $"All {seen.Health.Count} casts were at much less health, never above {highest:0}%");
        else if (cast.Chance == Always && seen.FightsWithLessHealthBefore(how.HealthPct) is > 0 and var tooEarly)
            yield return new CastProblem(ScriptFaults.Moment,
                $"In {tooEarly} fights it had less health long before the first cast, down to {seen.HealthBefore.Min():0}%, and did not cast: the event would come too early. " +
                $"The first casts came at {string.Join(", ", seen.Health.Take(ShownHealth).Select(h => $"{h:0}"))}%");

        if (how.HealthMinPct > 0 && seen.Health.Count(h => h < how.HealthMinPct - HealthTolerance) is > 0 and var weak && Amounts.IsMoreThanThird(weak, seen.Health.Count))
            yield return new CastProblem(ScriptFaults.Moment, $"{weak} of {seen.Health.Count} casts were at less health, down to {seen.Health.Min():0}%");
    }

    /// <summary>All of them.</summary>
    private static bool IsAtMoreHealth(CombatSpell how, List<float> seen) => seen.Count > 0 && seen.TrueForAll(h => h > how.HealthPct + HealthTolerance);

    /// <summary>With all casts at low health only the limit is wrong, when nothing tells that the event would come too early with a higher one.</summary>
    private static ScriptFaults FaultOfHealth(CombatObservation seen) =>
        seen.Health.Max() is <= CombatPlanner.LowHealthPct and var highest && seen.FightsWithLessHealthBefore(CombatPlanner.HealthLimitFor(highest)) == 0 ? ScriptFaults.Health : ScriptFaults.Moment;

    /// <summary>The event finds the creature itself, too, and only its health is known.</summary>
    public static IEnumerable<CastProblem> FriendHealthProblems(CombatSpell how, CombatObservation seen)
    {
        if (how.HealthPct > 0 && seen.HealthOnSelf.Count(h => h > how.HealthPct + HealthTolerance) is > 0 and var healthy && Amounts.IsMoreThanThird(healthy, seen.HealthOnSelf.Count))
            yield return new CastProblem(ScriptFaults.Moment, $"{healthy} of {seen.HealthOnSelf.Count} casts on itself were at more than {how.HealthPct}% health, up to {seen.HealthOnSelf.Max():0}%: " +
                                                              "something else starts it, e.g. an aura which it removes");
    }

    private IEnumerable<CastProblem> RepeatProblems(ScriptedCast cast, CombatSpell how, CombatObservation seen)
    {
        // the victim can be too close for the next one, nothing tells where it was
        // (nor if there was a friend which needed it again)
        var isAlwaysDue = cast.Chance == Always && how is not ({ Cast: CombatCast.Range, RangeMin: > 0 } or { Cast: CombatCast.HurtFriend or CombatCast.FriendWithoutBuff });
        // (a shooter whose enemy came to it stops)
        if ((how.IsMainSpell || how.RepeatMin <= CombatPlanner.MainSpellMs && seen.Range is { Max: > CombatPlanner.MeleeRange }) && seen.FightsWith < FightsOfShooter && seen.Repeat.Count < FightsOfShooter)
            isAlwaysDue = false;
        var timer = new TimeRange(how.RepeatMin, how.RepeatMax);
        if (Compare(seen.Repeat, timer) is { } repeat)
            yield return new CastProblem(ScriptFaults.Repeat, $"The next casts: {repeat}");
        else if (isAlwaysDue && TimerComparison.IsAlwaysMissed(seen.Repeat, how.RepeatMax))
            yield return new CastProblem(ScriptFaults.Repeat, $"The next casts: all {seen.Repeat.Count} came much later, after {TimeRange.Of(seen.Repeat)}");
        else if (isAlwaysDue && TimerComparison.IsAlwaysLater(seen.Repeat, timer))
            yield return new CastProblem(ScriptFaults.Repeat, $"The next casts: not one of {seen.Repeat.Count} came as soon as the timer says, they came after {TimeRange.Of(seen.Repeat)}");
        else if (TimerComparison.TooOftenAgain(seen.Repeat, timer, cast.Chance) is { } again)
            yield return new CastProblem(ScriptFaults.Chance, again);
        else if (TooOftenInFights(cast, timer) is { } often)
            yield return new CastProblem(ScriptFaults.Chance, often);
        else if (seen.Repeat.Count == 0 && isAlwaysDue && TimerComparison.IsNeverRepeated(seen.LongestWhileCasting, how.RepeatMax))
            yield return new CastProblem(ScriptFaults.Repeat, $"No fight had a second cast, one went on for {seen.LongestWhileCasting.Seconds()} without it");
    }

    /// <summary>Counts how many times the timer can have elapsed after the first cast of each fight, also after its last one: so short fights are no luck.</summary>
    private string? TooOftenInFights(ScriptedCast cast, TimeRange timer)
    {
        if (cast.Chance is <= 0 or >= Always || timer.Min <= 0)
            return null;
        int times = 0, chances = 0;
        foreach (var fight in comparison.Fights.Fights)
        {
            var casts = fight.Casts.Where(c => c.Spell == cast.Spell).ToList();
            if (casts.Count == 0)
                continue;
            var again = casts.Count - 1;
            times += again;
            chances += Math.Max(again, TimerComparison.MostTimes(fight.EndMs - casts[0].TimeMs, timer.Min));
        }
        return TimerComparison.IsTooOften(times, chances, cast.Chance)
            ? $"After the first cast of a fight it came {times} times more, and the timer elapsed at most {chances} times: the script does it in {cast.Chance}%" : null;
    }

    private IEnumerable<CastProblem> OnceProblems(ScriptedCast cast, CombatSpell how, CombatObservation seen)
    {
        if (seen.Repeat.Count > 0 && !(how.Cast == CombatCast.Aggro && IsAfterNewEnemies(cast.Spell)))
            yield return new CastProblem(ScriptFaults.Repeat, $"The script casts it once, it was cast again after {TimeRange.Of(seen.Repeat)}");
    }

    private static IEnumerable<CastProblem> FightsWithoutOpening(CombatObservation seen)
    {
        var without = seen.WholeWithoutMs.Count(ms => TimerComparison.IsOver(ms, AggroMs));
        if (without >= EnoughOccasions && without > seen.WholeFightsWith)
            yield return new CastProblem(ScriptFaults.Chance, $"Only {seen.WholeFightsWith} of {seen.WholeFightsWith + without} fights had it: it needs a chance or a condition");
    }

    private IEnumerable<CastProblem> FightsWithoutCast(CombatSpell how, CombatObservation seen)
    {
        // the end of a fight after the last cast counts, too
        var all = CountOf(fights.Fights, how);
        // creatures which fight each other all the time: the fights seen from their beginning tell more, when there are enough
        var whole = CountOf(fights.Fights.Where(f => f.StartMs != null), how);
        if (all.Without >= EnoughOccasions && all.Without > all.With && !(whole.With >= EnoughOccasions && whole.With >= whole.Without))
            yield return new CastProblem(ScriptFaults.FirstTime | ScriptFaults.Chance, $"{all.Without} fights were long enough for it and had no cast, {all.With} fights had one");
        if (all.WithoutNext >= EnoughOccasions && all.WithoutNext > ClearlyMore * seen.Repeat.Count)
            yield return new CastProblem(ScriptFaults.Repeat, $"{all.WithoutNext} times the fight was long enough for the next cast and it did not come, {seen.Repeat.Count} times it came");
    }

    /// <summary>The timer runs only in the phase: it can be later than its times, but never faster.</summary>
    public static IEnumerable<CastProblem> TooFastInPhase(CombatSpell how, CombatObservation seen)
    {
        if (how.Cast != CombatCast.Timed)
            yield break;
        if (seen.First.Count > 0 && seen.First.Count(first => TimerComparison.IsEarly(first, how.FirstMin)) * 2 > seen.First.Count)
            yield return new CastProblem(ScriptFaults.FirstTime, $"The first cast came after {TimeRange.Of(seen.First)}, sooner than the timer of its phase can be");
        if (how.RepeatMax > 0 && seen.Repeat.Count > 0 && seen.Repeat.Count(pause => TimerComparison.IsEarly(pause, how.RepeatMin)) * 2 > seen.Repeat.Count)
            yield return new CastProblem(ScriptFaults.Repeat, $"The next casts came after {TimeRange.Of(seen.Repeat)}, sooner than the timer of its phase can be");
    }

    /// <summary>The timers of several events with the same spell run at the same time.</summary>
    /// <returns>null = the casts are enough for all of them, or it is the first event</returns>
    public string? WhyTooMany(ScriptedCast cast)
    {
        var together = script.Casts.Where(c => c.Spell == cast.Spell && c is { Chance: Always, How: { Cast: CombatCast.Timed, RepeatMax: > 0 } } && script.IsAlwaysCast(c)).ToList();
        if (together.IndexOf(cast) < 1)
            return null;
        int wanted = 0, seen = 0;
        foreach (var fight in fights.Fights)
        {
            wanted += together.Sum(c => CountOf(c.How!, fight));
            seen += fight.Casts.Sum(c => c.Spell != cast.Spell ? 0 : c.IsTwice ? 2 : 1);
        }
        return wanted < 2 * EnoughOccasions || seen * 3 > wanted * 2 ? null
            : $"The events {string.Join(", ", together.Select(c => c.Place.Index))} cast it together about {wanted} times in these fights, it was cast {seen} times: one of them is enough";

        static int CountOf(CombatSpell how, Fight fight) =>
            FirstMaxOf(how, fight) is { } first && fight.EndMs - fight.SeenFromMs - first is >= 0 and var rest ? 1 + (int)(rest / how.RepeatMax) : 0;
    }

    // ---- what is only strange ----------------------------------------------------------------------

    /// <summary>For a cast without problems. The timers are only compared when no other event casts the spell.</summary>
    /// <returns>why nothing can be told, null = the times are right</returns>
    public string? WhyUnclear(ScriptedCast cast, CombatObservation seen, bool isOnlyOne)
    {
        if (cast is { Chance: Always, How: { RepeatMax: > 0 } timer } && seen.Repeat.Count == 0 && TimerComparison.IsOver(seen.LongestWithout, timer.RepeatMax))
            return $"{(seen.First.Count > 0 ? "The first cast is right" : "The beginnings of the fights with the cast were not seen")}, " +
                $"but the next one had to come after {timer.RepeatMax.Seconds()}, " +
                   $"and a fight went on for {seen.LongestWithout.Seconds()} without it: rather the repeat time is longer";
        if (isOnlyOne && WhyLate(cast, seen) is { } late)
            return late;
        if (isOnlyOne && cast.How is { Cast: CombatCast.Timed } timed && IsBeginningUnclear(seen) && TimerComparison.IsEarly(seen.First[0], timed.FirstMin))
            return "It was cast in the moment in which the client was told of the only fight: that can have begun earlier, so the first time is not compared";
        return cast is { Chance: Always, InPhase: null, How.Cast: CombatCast.Timed } && seen.First.Count == 0 && seen.Repeat.Count == 0
            ? "It was cast in fights, but no fight showed how long after its beginning, or two casts: the times are not compared" : null;
    }

    /// <summary>Every time came later than the timer, but they are too few for a mistake: the creature can have been busy.</summary>
    /// <returns>null = at least one time fits</returns>
    private static string? WhyLate(ScriptedCast cast, CombatObservation seen)
    {
        if (cast is not { Chance: Always, How: { Cast: CombatCast.Timed } or { Cast: CombatCast.Range, RangeMin: 0 } } || cast.How is not { } how)
            return null;
        if (how.Cast == CombatCast.Timed && seen.First.Count > 0 && seen.First.All(ms => TimerComparison.IsOver(ms, how.FirstMax)))
            return Late("first cast", seen.First, new TimeRange(how.FirstMin, how.FirstMax));
        return how.RepeatMax > 0 && seen.Repeat.Count > 0 && seen.Repeat.All(ms => TimerComparison.IsOver(ms, how.RepeatMax))
            ? Late("next cast", seen.Repeat, new TimeRange(how.RepeatMin, how.RepeatMax)) : null;

        static string Late(string which, IReadOnlyCollection<int> times, TimeRange timer) =>
            $"The {which} came only after {TimeRange.Of(times)} ({times.Count} seen), the timer says {timer}. " +
            "Too few to tell if the timer is wrong or the creature was busy: more sniffs can tell it";
    }

    /// <summary>One pause a bit shorter than the timer changes no script, but the timer can't be right.</summary>
    /// <returns>null = none was shorter</returns>
    public static string? TooLongPause(ScriptedCast cast, CombatObservation seen) =>
        cast.How is { RepeatMax: > 0 } how && seen.Repeat.Count > 0 && seen.Repeat.Min() is var shortest && TimerComparison.IsEarly(shortest, how.RepeatMin)
            ? $"But it came again after {shortest.Seconds()} ({seen.Repeat.Count} pause{(seen.Repeat.Count == 1 ? "" : "s")} seen), and the timer says {new TimeRange(how.RepeatMin, how.RepeatMax)}: a timer is never early, so its shortest time is rather {shortest.Seconds()} or less" : null;

    /// <returns>null = nothing is strange with its times</returns>
    public static string? TooWide(ScriptedCast cast, CombatObservation seen)
    {
        if (cast.How is not { Cast: not (CombatCast.Death or CombatCast.Spawn) } how)
            return null;
        if (how.Cast == CombatCast.LowHealth && seen.Health.Count >= EnoughHealth && seen.Health.Max() is var highest && highest < how.HealthPct - MuchHealth)
            return $"But it was never cast above {highest:0}% health, the event comes at {how.HealthPct}%: rather too early, unless the hits were that hard";
        if (how.Cast == CombatCast.Timed && new TimeRange(how.FirstMin, how.FirstMax) is var first && TimerComparison.IsRatherShorter(seen.First, first))
            return Hint("first cast", seen.First, first);
        return how.RepeatMax > 0 && new TimeRange(how.RepeatMin, how.RepeatMax) is var repeat && TimerComparison.IsRatherShorter(seen.Repeat, repeat)
            ? Hint("next casts", seen.Repeat, repeat) : null;

        static string Hint(string what, IReadOnlyCollection<int> times, TimeRange timer) =>
            $"But the timer of the {what} ({timer}) is rather too wide: seen only after {TimeRange.Of(times)}. Short fights do not show later ones";
    }

    // ---- when it had to come -----------------------------------------------------------------------

    /// <summary>How many times the spell had to be cast, a few of each fight.</summary>
    public int Occasions(ScriptedCast cast) => fights.Fights.Sum(f => Math.Min(MaxOccasionsInFight, Occasions(cast, f)));

    public int FightsWithOccasion(ScriptedCast cast) => fights.Fights.Count(f => Occasions(cast, f) > 0);

    private int Occasions(ScriptedCast cast, Fight fight) => !script.RunsIn(cast.Place, fight.Mode) ? 0 : cast.How switch
    {
        { Cast: CombatCast.Timed } how when FirstMaxOf(how, fight) is { } first => TimerComparison.CountOf(fight.EndMs - fight.SeenFromMs, first, how.RepeatMax),
        { Cast: CombatCast.Range, RangeMin: 0, RangeMax: >= LongRange, RepeatMax: > 0 } how => TimerComparison.CountOf(fight.EndMs - fight.SeenFromMs, how.RepeatMax, how.RepeatMax),
        { Cast: CombatCast.Aggro } => fight.StartMs is { } start && fight.EndMs - start > OpeningMs ? 1 : 0,
        _ => 0
    };

    /// <summary>Until the first cast which had to be seen. In a fight which was seen from the middle it is any of them.</summary>
    /// <returns>null = it can be over already</returns>
    private static int? FirstMaxOf(CombatSpell how, Fight fight) => fight.StartMs != null ? how.FirstMax : how.RepeatMax > 0 ? Math.Max(how.FirstMax, how.RepeatMax) : null;

    /// <summary>All casts but the first one of a fight came right after the creature saw another enemy.</summary>
    private bool IsAfterNewEnemies(uint spell) =>
        fights.Fights.All(f => f.Casts.Where(c => c.Spell == spell).Skip(1).All(c => f.Reactions.Any(seenMs => c.TimeMs >= seenMs && c.TimeMs - seenMs <= AggroMs)));

    /// <param name="With">fights with the cast</param>
    /// <param name="Without">fights which were long enough for the first cast, and had none</param>
    /// <param name="WithoutNext">fights which went on long enough after the last cast</param>
    private readonly record struct FightCounts(int With, int Without, int WithoutNext);

    private static FightCounts CountOf(IEnumerable<Fight> some, CombatSpell how)
    {
        var counts = new FightCounts();
        foreach (var fight in some)
        {
            var isSilent = IsSilent(fight, how);
            if (fight.Casts.Any(c => c.Spell == how.Spell))
                counts = counts with { With = counts.With + 1, WithoutNext = counts.WithoutNext + (isSilent ? 1 : 0) };
            else if (isSilent)
                counts = counts with { Without = counts.Without + 1 };
        }
        return counts;
    }

    private static bool IsSilent(Fight fight, CombatSpell how)
    {
        long? last = null;
        foreach (var cast in fight.Casts)
            if (cast.Spell == how.Spell)
                last = cast.TimeMs;
        return last is { } time ? how.RepeatMax > 0 && TimerComparison.IsOver(fight.EndMs - time, how.RepeatMax)
            : FirstMaxOf(how, fight) is { } first && TimerComparison.IsOver(fight.EndMs - fight.SeenFromMs, first);
    }

    /// <returns>null = it can be the chance of the script</returns>
    private string? TooOften(ScriptedCast cast, CombatSpell how)
    {
        if (cast.Chance is <= 0 or >= Always || how.Cast is not (CombatCast.Timed or CombatCast.Aggro))
            return null;
        var until = how.Cast == CombatCast.Aggro ? AggroMs : how.FirstMax + TimerComparison.LateMs;
        var (times, occasions) = (0, 0);
        foreach (var fight in fights.Fights)
        {
            if (fight.StartMs is not { } start)
                continue;
            var isCast = fight.Casts.Any(c => c.Spell == cast.Spell && c.TimeMs - start <= until);
            if (isCast)
                times++;
            if (isCast || fight.EndMs - start > until)
                occasions++;
        }
        return TimerComparison.IsTooOften(times, occasions, cast.Chance) ? $"{times} of {occasions} fights had it at that time, the script casts it in {cast.Chance}%" : null;
    }

    /// <returns>what is wrong, null = the timer can be the one of the sniff</returns>
    public string? Compare(IReadOnlyCollection<int> seen, TimeRange timer) =>
        TimerComparison.Compare(seen, timer) ?? TimerComparison.CompareWidth(seen, timer, longestFightMs);
}
