using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>
/// Makes a script out of observed casts. A sniff shows only a few short fights: many spells are seen once per fight, and
/// what made the creature cast can't be seen at all. So the scripts of other creatures with the same spell help: how it is
/// cast is taken from them, unless the sniff shows something else.
/// </summary>
public static class CombatPlanner
{
    private const int AggroMs = 1000;
    public const int LowHealthPct = 55;
    /// <summary>The health of a precedent can be so much less than the one which was seen.</summary>
    private const int HealthSlackPct = 5;
    /// <summary>A timer rarely ends right then: what comes only with so little health is made by it.</summary>
    public const int NearDeathPct = 5;
    /// <summary>In the update in which the fight begins.</summary>
    private const int AtOnceMs = 100;
    private const int UsualHurtPct = 50;
    /// <summary>A caster which repeats a spell so soon does nothing else.</summary>
    public const int MainSpellMs = 4500;
    private const int MainSpellRange = 40;
    /// <summary>A caster with no shorter pause than that would only stand there: it fights in melee.</summary>
    private const int MaxMainSpellPauseMs = 6000;
    /// <summary>The enemy is not that near from the start.</summary>
    private const int NearRange = 10;
    /// <summary>Later than an enemy who runs to the creature.</summary>
    private const int NotAtOnceMs = 2000;
    /// <summary>An enemy is in melee range by then.</summary>
    private const int ReachesEnemyMs = 6000;
    /// <summary>Whoever is farther away is not in melee.</summary>
    internal const int MeleeRange = 5;
    private const int BowRange = 30;

    /// <returns>one event, two for a heal of itself and of friends, or one for each step of the health</returns>
    public static IEnumerable<CombatSpell> PlanAll(CombatObservation seen, IReadOnlyList<CombatPrecedent> precedents, List<string> notes, string name)
    {
        if (HealthSteps.Find(seen) is { } steps)
        {
            notes.Add($"{name}: in every fight it comes at about the same health, {string.Join(", ", steps)}%: an event of the health for each");
            return steps.Select(step => new CombatSpell { Spell = seen.Spell, Cast = CombatCast.LowHealth, HealthPct = step, Target = TargetOf(seen, CombatCast.LowHealth, null) });
        }
        if (seen.Sides is not { } sides)
            return [Plan(seen, precedents, notes, name)];
        notes.Add($"{name}: {sides.OnItself.OnSelf} casts on itself, never above {sides.OnItself.Health.Max():0}% health, and {sides.OnFriends.OnOthers} on others: the draft has an event for each");
        var ofFriends = precedents.ToLookup(p => p.Cast.Cast == CombatCast.HurtFriend);
        return [Plan(sides.OnItself, [.. ofFriends[false]], notes, name), Plan(sides.OnFriends, [.. ofFriends[true]], notes, name)];
    }

    /// <summary>The enemy was there long before each first cast, and the pauses until then are similar: a timer does it, and no distance.</summary>
    private static bool IsAlwaysLate(CombatObservation seen) => seen.First.Count >= CombatTimes.EnoughSamples && seen.First.Min() > ReachesEnemyMs && !CombatTimes.IsAnyTime(CombatTimes.First(seen, null));

    public static CombatSpell Plan(CombatObservation seen, IReadOnlyList<CombatPrecedent> precedents, List<string> notes, string name)
    {
        var groups = precedents.GroupBy(p => p.Cast.Cast).Where(g => Fits(g.Key, g.ToList(), seen)).OrderByDescending(g => g.Select(p => p.Entry).Distinct().Count()).ToList();
        var likeThis = groups.Count > 0 ? groups[0].Select(p => p.Cast).ToList() : null;
        var cast = seen.IsOnlyInOpenings ? CombatCast.Aggro : likeThis?[0].Cast ?? Guess(seen);
        var target = TargetOf(seen, cast, likeThis);
        var first = cast == CombatCast.Timed ? CombatTimes.First(seen, likeThis) : default;
        var draftedFirst = first;
        if (cast == CombatCast.Timed && CombatTimes.IsAnyTime(first))
        {
            notes.Add(DraftQuestion.Of($"{name}: the first casts came {TimeRange.Of(seen.First)} after the start of the fights, too different for a timer. The draft begins with the early ones, but rather something else makes it cast: a distance, a condition, an enemy which is no player"));
            draftedFirst = CombatTimes.Early(first);
        }
        var repeat = CombatTimes.Repeats(seen, likeThis, cast, notes, name);
        var range = cast == CombatCast.Range ? RangeOf(seen, likeThis) : default;
        var isMain = !IsRareOrLate(seen, repeat) && (seen.Repeat.Count < (likeThis == null ? 1 : CombatTimes.EnoughSamples) || seen.Repeat.Min() <= MaxMainSpellPauseMs) &&
                     (likeThis == null ? cast == CombatCast.Range && !IsFromAfar(seen) && (seen.IsShot || !NeedsDistance(seen)) : likeThis.Count(p => p.IsMainSpell) * 2 > likeThis.Count);
        if (cast == CombatCast.Range && !isMain && (ComesAfterEnemy(seen, range) || IsAlwaysLate(seen)))
            (cast, range, first, draftedFirst) = (CombatCast.Timed, default, CombatTimes.First(seen, null), CombatTimes.First(seen, null));
        var comesUntil = cast == CombatCast.Aggro ? AggroMs : first.Max;
        var chance = cast is CombatCast.Timed or CombatCast.Aggro ? ChanceOf(seen, comesUntil, cast == CombatCast.Aggro) : CombatSpell.Always;
        var healthPct = HealthPctOf(seen, cast, likeThis);

        if (chance != CombatSpell.Always)
            notes.Add($"{name}: only {seen.FightsWith} of {seen.FightsWith + seen.WithoutMs.Count(ms => TimerComparison.IsOver(ms, comesUntil))} fights which " +
                "were long enough had it. The chance stands for that, the reason can be another one: a distance, the health");
        else if (cast == CombatCast.Timed && seen.FightsWithout >= CombatTimes.EnoughSamples && seen.FightsWithout > seen.FightsWith)
            notes.Add($"{name}: only {seen.FightsWith} of {seen.FightsWith + seen.FightsWithout} fights had it: it may need a chance, a later first cast or a condition");
        if (repeat.Max > 0 && chance == CombatSpell.Always && !(cast == CombatCast.Range && range.Min >= MeleeRange) && seen.Stops(repeat.Max))
            notes.Add(DraftQuestion.Of($"{name}: it stopped. A fight went on for {seen.LongestWithout.Seconds()} after its last cast: it had no mana left, or it belongs to a phase of the fight or to a condition" +
                (seen.OnSelf > seen.OnOthers ? " (e.g. its aura has all its stacks: see spell_info)" : "")));
        if (cast == CombatCast.Range && seen.First.Count > 0 && seen.First.Min() > ReachesEnemyMs)
            notes.Add(DraftQuestion.Of($"{name}: the first one came {TimeRange.Of(seen.First)} after the start of the fight, the draft casts it as soon as the enemy is in range: rather a timer, or a later phase of the fight"));
        if (cast == CombatCast.Timed && HealthSteps.IsPossible(seen))
            notes.Add(seen.Repeat.Count == 0
                ? $"{name}: cast once, at {seen.Health[0]:0}% health. The draft has a timer, but the health can start it as well"
                : DraftQuestion.Of($"{name}: a timer, or its health? In the only fight it was cast at {string.Join(", ", seen.Health.Select(pct => $"{pct:0}%"))} health, with pauses of {string.Join(", ", seen.Repeat.Select(r => r.Seconds()))}. " +
                                   "The draft has a timer: take events of the health when the pauses mean nothing"));
        if (seen.IsTwice)
            notes.Add($"{name}: cast twice in the same moment, {seen.Twice} of {seen.OnSelf + seen.OnOthers} times. The draft does it once: add the same event again if that is meant");
        if (target == CombatTarget.Victim && seen is { OnVictim: 0, OnOtherEnemy: > 0 })
            notes.Add($"{name}: the {seen.OnOtherEnemy} cast(s) whose target is known were not on the victim, too few to be sure: perhaps it is for a random enemy");
        if (target == CombatTarget.RandomEnemyButVictim)
            notes.Add($"{name}: never on the victim, so who fights alone with it never sees it. Take any random enemy when that is not meant");
        if (likeThis != null)
            notes.Add($"{name}: cast like in the scripts of {groups[0].Select(p => p.Entry).Distinct().Count()} other creature(s)");
        else if (cast == CombatCast.LowHealth && seen is { IsHeal: false, IsSuicide: false } && seen.Health.Count < CombatTimes.EnoughSamples)
            notes.Add($"{name}: a guess, it was seen only {seen.Health.Count.Times()} with a known health, at {seen.Health.Max():0}%: a timer which came late looks the same");
        if (seen.IsSuicide)
            notes.Add(DraftQuestion.Of($"{name}: the creature kills itself with it. See with sniff_events what it says and casts before: all of that is rather one sequence"));
        if (cast == CombatCast.LowHealth && seen.FightsWithLessHealthBefore(healthPct) is > 0 and var waited)
            notes.Add(DraftQuestion.Of($"{name}: in {waited} fights it had down to {seen.HealthBefore.Min():0}% health for a while and did not cast yet. " +
                "So the health alone does not start it: rather it is a step which comes some time after (the creature is defeated, then it heals), " +
                "see what else happens then with sniff_events"));

        return new CombatSpell
        {
            Spell = seen.Spell, Cast = cast, Target = target, FirstMin = draftedFirst.Min, FirstMax = draftedFirst.Max, RepeatMin = repeat.Min, RepeatMax = repeat.Max,
            HealthPct = healthPct,
            RangeMin = range.Min,
            RangeMax = range.Max,
            IsMainSpell = isMain, Reach = (int)(seen.Range?.Max ?? 0),
            Chance = chance,
            // (the scripts of the others can have more to say than what fits this creature)
            NeedsNoAura = seen.OverOwnAura == 0 && likeThis != null && MostFrequent(likeThis.Select(p => p.NeedsNoAura)),
            OnlyPlayers = target.IsRandom && seen.OnCreatures == 0 && likeThis != null && MostFrequent(likeThis.Select(p => p.OnlyPlayers)),
            CastFlags = FlagsOf(seen, likeThis)
        };
    }

    /// <summary>A script which casts it at once, and so without the cast bar of this creature, does not know better.</summary>
    private static int FlagsOf(CombatObservation seen, List<CombatSpell>? likeThis) =>
        likeThis?.Where(p => !p.IsTriggered || seen.WithBar == 0).Select(p => p.CastFlags).ToList() is { Count: > 0 } flags ? MostFrequent(flags) : 0;

    private static CombatTarget TargetOf(CombatObservation seen, CombatCast cast, List<CombatSpell>? likeThis) => cast switch
    {
        CombatCast.HurtFriend or CombatCast.FriendWithoutBuff => CombatTarget.Friend,
        _ when seen.IsAroundCaster || !seen.NeedsEnemy && seen.OnSelf + seen.WithoutTarget > seen.SurelyOnOthers => CombatTarget.Self,
        _ when seen.IsOnRandomEnemy => seen.IsNeverOnVictim ? CombatTarget.RandomEnemyButVictim : CombatTarget.RandomEnemy,
        _ when seen.IsOnlyOnVictim => CombatTarget.Victim,
        _ when likeThis != null && MostFrequent(likeThis.Select(p => p.Target)) is var like && (like != CombatTarget.Self || seen.OnOthers == 0 && !seen.NeedsEnemy) => like,
        _ => CombatTarget.Victim
    };

    private static int HealthPctOf(CombatObservation seen, CombatCast cast, List<CombatSpell>? likeThis) => cast switch
    {
        CombatCast.LowHealth => BelowUnused(likeThis != null ? CombatTimes.Median(likeThis.Select(p => p.HealthPct)) : HealthOf(seen), seen),
        CombatCast.HurtFriend when seen.HealthOfOthers.Count >= CombatTimes.EnoughSamples => HurtStepOf(seen.HealthOfOthers),
        // (the few which were seen have to fit, too)
        CombatCast.HurtFriend => Math.Max(likeThis != null && CombatTimes.Median(likeThis.Select(p => p.HealthPct)) is > 0 and var pct ? pct : UsualHurtPct,
            seen.HealthOfOthers.Concat(seen.HealthOnSelf).ToList() is { Count: > 0 } known ? HurtStepOf(known) : 0),
        _ => 0
    };

    /// <summary>The health which scripts wait for, in percent.</summary>
    private static readonly int[] HurtSteps = [25, 50, 75, 90];
    /// <summary>One in so many was hit in the meantime: the client knows of more health than the server.</summary>
    private const int StaleHealthOf = 4;

    /// <summary>The least step which nearly all of the healed were below.</summary>
    private static int HurtStepOf(IReadOnlyCollection<float> health)
    {
        var highest = health.Order().ElementAt(health.Count - 1 - health.Count / StaleHealthOf);
        return HurtSteps.FirstOrDefault(step => highest <= step + HealthInaccuracyPct, HurtSteps[^1]);
    }

    private const float HealthInaccuracyPct = 2.5f;

    /// <summary>From one distance to the other, in yards.</summary>
    private readonly record struct Reach(int Min, int Max);

    private static Reach RangeOf(CombatObservation seen, List<CombatSpell>? likeThis)
    {
        if (likeThis != null)
        {
            var like = new Reach(CombatTimes.Median(likeThis.Select(p => p.RangeMin)), CombatTimes.Median(likeThis.Select(p => p.RangeMax)));
            // (some scripts let shooters shoot only when the enemy is next to them)
            if (seen is not { IsShot: true, Range.Max: >= BowRange } || like.Max > MeleeRange)
                return InReach(seen.Range, like);
        }
        return InReach(seen.Range, IsFromAfar(seen) ? new Reach(MeleeRange, BowRange) : new Reach(0, MainSpellRange));
    }

    /// <summary>In most of the fights it had to come and did not.</summary>
    /// <param name="seen">all casts of the spell</param>
    /// <param name="firstMax">when it had to come</param>
    /// <param name="onlyWhole">a fight which was seen from the middle does not tell what came at its beginning</param>
    private static int ChanceOf(CombatObservation seen, int firstMax, bool onlyWhole)
    {
        const int step = 5;
        // creatures which fight each other all the time: when it comes tell only the beginnings
        var missedWhole = seen.WholeWithoutMs.Count(ms => TimerComparison.IsOver(ms, firstMax));
        if (seen.WholeFightsWith >= CombatTimes.EnoughSamples && seen.WholeFightsWith >= missedWhole)
            return CombatSpell.Always;
        var (with, missed) = onlyWhole ? (seen.WholeFightsWith, missedWhole) : (seen.FightsWith, seen.WithoutMs.Count(ms => TimerComparison.IsOver(ms, firstMax)));
        return missed >= CombatTimes.EnoughSamples && missed > with && with > 0
            ? Math.Max(step, (int)Math.Round((double)CombatSpell.Always * with / (with + missed) / step) * step) : CombatSpell.Always;
    }

    /// <summary>The scripts of the others say something else than what the sniff shows of this creature.</summary>
    private static bool Fits(CombatCast cast, List<CombatPrecedent> precedents, CombatObservation seen) => cast switch
    {
        CombatCast.Death or CombatCast.Spawn => false,
        CombatCast.Aggro => seen.Repeat.Count == 0 && (seen.First.Count == 0 ? !seen.FirstInSight.Exists(ms => ms > 2 * AggroMs) : seen.BeginsFights(2 * AggroMs)),
        // (it heals others: its own health tells nothing)
        CombatCast.LowHealth when seen is { IsHeal: true, IsForFriends: true, SurelyOnOthers: > 0 } => false,
        CombatCast.LowHealth => seen.Health.Count == 0 || seen.Health.Max() <= CombatTimes.Median(precedents.Select(p => p.Cast.HealthPct)) + HealthSlackPct,
        CombatCast.HurtFriend or CombatCast.FriendWithoutBuff => !seen.IsAroundCaster,
        // (a timer finds no friend: the others cast it on themselves, or on the enemy)
        _ when seen is { IsForFriends: true, IsAroundCaster: false } && seen.SurelyOnOthers > seen.OnSelf => false,
        // once, long after the enemy was there: a shooter shoots all the time
        CombatCast.Range when seen is { First.Count: > 0, Repeat.Count: 0 } && seen.First.Min() >= LateMs && CombatTimes.Median(precedents.Select(p => p.Cast.RepeatMin)) <= MainSpellMs => false,
        // it would cast as soon as the enemy is there, not only later
        // each of many fights begins with it, no matter how far away the enemy is
        CombatCast.Range when seen.First.Count >= CombatTimes.ManySamples && seen.FightsWithout == 0 && seen.BeginsFights(AggroMs) => false,
        CombatCast.Range when seen.IsCastInMelee && CombatTimes.Median(precedents.Select(p => p.Cast.RangeMin)) >= MeleeRange => false,
        CombatCast.Range => seen.First.Count < 2 || seen.First.Min() <= ReachesEnemyMs || CombatTimes.Median(precedents.Select(p => p.Cast.RangeMin)) > MeleeRange,
        _ => !IsFromAfar(seen) && !IsOfLowHealth(seen)
    };

    /// <summary>A caster which stands far away for such a spell would do nothing most of the time, or at the beginning of each fight.</summary>
    private static bool IsRareOrLate(CombatObservation seen, TimeRange repeat) =>
        repeat.Min > MaxMainSpellPauseMs || seen.First.Count >= CombatTimes.EnoughSamples && seen.First.Min() > ReachesEnemyMs;

    /// <summary>The range is not what it waits for: it comes long after the enemy is there.</summary>
    private static bool ComesAfterEnemy(CombatObservation seen, Reach range) => range.Min < MeleeRange && seen.First.Count > 0 &&
        (seen.First.Min() > ReachesEnemyMs || range.Min == 0 && seen.First.Count >= CombatTimes.ManySamples && seen.First.Min() > TimerComparison.LateMs ||
         seen.First.Count >= CombatTimes.EnoughSamples && seen.First.Max() > 2 * ReachesEnemyMs && (range.Max > NearRange || seen.First.Min() >= NotAtOnceMs));

    /// <summary>From farther away the cast would only fail.</summary>
    private static Reach InReach(SpellRange? range, Reach usual)
    {
        if (range is not { Max: > 0 } reach)
            return usual;
        var (min, max) = (Math.Max(usual.Min, (int)MathF.Ceiling(reach.Min)), Math.Min(usual.Max, (int)reach.Max));
        return min < max ? new Reach(min, max) : new Reach((int)MathF.Ceiling(reach.Min), (int)reach.Max);
    }

    /// <summary>Most of the fights have no shot: the enemy was next to it.</summary>
    private static bool IsFromAfar(CombatObservation seen) => seen.IsRangedAttack && seen.FightsWithout >= CombatTimes.EnoughSamples && seen.FightsWithout > seen.FightsWith;

    /// <summary>A charge: it can't be cast on who is next to the creature, so it waits until the enemy is farther away.</summary>
    private static bool NeedsDistance(CombatObservation seen) => seen.Range?.Min >= MeleeRange && seen.OnOthers > seen.OnSelf;

    /// <summary>A timer casts at any health.</summary>
    private static bool IsOfLowHealth(CombatObservation seen) => IsNearDeath(seen) || IsLastDeed(seen) || IsLastPhase(seen) || seen.Health.Count >= CombatTimes.EnoughSamples && seen.Health.Max() <= LowHealthPct
        && !IsAtOneTime(seen) && (seen.OnSelf > seen.OnOthers || IsAtOneHealth(seen) || IsMissedByLongFight(seen));

    private const int LastPhasePct = 35, LastPhaseMs = 45000;

    /// <summary>Once, and long after the start of the fight: a timer rarely waits so long, and then for this moment.</summary>
    private static bool IsLastPhase(CombatObservation seen) => seen is { Repeat.Count: 0, IsShot: false, First.Count: > 0, Health.Count: > 0 } &&
        seen.First.Min() >= LastPhaseMs && seen.Health.Max() is > 0 and <= LastPhasePct;

    /// <summary>In milliseconds.</summary>
    private const int SameTime = 1500;

    /// <summary>Always about so long after the beginning of the fight, no matter how much health it has then: a timer.</summary>
    internal static bool IsAtOneTime(CombatObservation seen)
    {
        if (seen.IsHeal || seen.First.Count < CombatTimes.EnoughSamples || seen.Health.Count == 0)
            return false;
        var (time, health) = (seen.First.Max() - seen.First.Min(), seen.Health.Max() - seen.Health.Min());
        return seen.First.Count >= CombatTimes.ManySamples && time <= SameTime && health > SameHealth
            // (few of them, or a timer with a range: then the health has to be very different)
            || health > VeryOtherHealth && time <= seen.First.Min() / SimilarTimeOf;
    }

    /// <summary>In percent of its health: who waits for it casts soon after it is below.</summary>
    private const int VeryOtherHealth = 20;
    /// <summary>The latest one comes later than the first one by at most one in so many.</summary>
    private const int SimilarTimeOf = 3;

    /// <summary>(without health it lives on for a scene, or it is shielded and goes on fighting: that tells nothing)</summary>
    private static bool IsNearDeath(CombatObservation seen) => seen.Repeat.Count == 0 && seen.Health.Count > 0 && seen.Health.Max() is > 0 and <= NearDeathPct;

    /// <summary>It kills itself when it is about to lose: a timer would do it in the middle of the fight.</summary>
    private static bool IsLastDeed(CombatObservation seen) => seen is { IsSuicide: true, Health.Count: > 0 } && seen.Health.Max() <= LowHealthPct;

    /// <summary>One fight went on so much longer without the cast that a timer had to make it.</summary>
    private const int MuchLonger = 4;

    private static bool IsMissedByLongFight(CombatObservation seen) => seen.Repeat.Count == 0 && seen.First.Count > 0
        && seen.WithoutMs.Exists(ms => ms >= CombatTimes.UsualRepeatMax && ms >= MuchLonger * seen.First.Max());

    /// <summary>In percent of its health.</summary>
    private const int SameHealth = 10;

    /// <summary>Once in each fight and always at about the same health, after very different times.</summary>
    private static bool IsAtOneHealth(CombatObservation seen) => seen.Repeat.Count == 0 && seen.Health.Count >= CombatTimes.ManySamples && seen.Health.Max() - seen.Health.Min() <= SameHealth &&
                                                                 seen.First.Count >= CombatTimes.ManySamples && seen.First.Max() * 2 >= seen.First.Min() * 3;

    private static CombatCast Guess(CombatObservation seen)
    {
        if (IsFromAfar(seen))
            return CombatCast.Range;
        if (seen is { IsHeal: true, OnOthers: 0 } && IsOfLowHealth(seen))
            return CombatCast.LowHealth;
        if (seen.IsForFriends && !seen.IsAroundCaster && (seen.IsHeal || seen.OnOthers > seen.OnSelf))
            return seen.IsHeal ? CombatCast.HurtFriend : CombatCast.FriendWithoutBuff;
        if (seen.IsShot && seen.Repeat.Count > 1 && CombatTimes.Median(seen.Repeat) <= MainSpellMs)
            return CombatCast.Range;
        if (IsOfLowHealth(seen) || seen.IsHeal && seen.Health.Count > 0 && seen.Health.Max() <= LowHealthPct && seen.OnSelf > seen.OnOthers)
            return CombatCast.LowHealth;
        if (seen.IsOncePerFight && seen.First.Count > 0 && seen.First.Max() <= 2 * AggroMs)
            return CombatCast.Aggro;
        if (seen.BeginsFights(AggroMs) && (seen.First.Count >= CombatTimes.EnoughSamples || seen.LongestWithout >= CombatTimes.UsualRepeatMin))
            return CombatCast.Aggro;
        // (in curated scripts most spells without a range which come at once are of the aggro, but attacks come again)
        if (seen is { IsShot: false, FightsWithout: 0, Range.Max: <= 0 } && seen.BeginsFights(AtOnceMs))
            return CombatCast.Aggro;
        return NeedsDistance(seen) ? CombatCast.Range : CombatCast.Timed;
    }

    /// <summary>It did not cast with the health it had before.</summary>
    private static int BelowUnused(int pct, CombatObservation seen)
    {
        if (seen.HealthBefore.Count == 0 || seen.Health.Count == 0 || seen.HealthBefore.Min() is var before && pct <= before)
            return pct;
        var lower = (int)before / HealthStep * HealthStep;
        return lower >= seen.Health.Max() ? lower : Math.Min(pct, HealthOf(seen));
    }

    private const int HealthStep = 5;
    /// <summary>What comes only so long after the start of the fight is not what the creature fights with.</summary>
    private const int LateMs = 10000;

    private static int HealthOf(CombatObservation seen) => HealthLimitFor(seen.Health.Max());

    /// <param name="highest">the health of the first cast which has to be possible, in percent</param>
    internal static int HealthLimitFor(float highest) => Math.Max(HealthStep, (int)MathF.Ceiling(highest / HealthStep) * HealthStep);

    private static T MostFrequent<T>(IEnumerable<T> values) => values.GroupBy(v => v).OrderByDescending(g => g.Count()).First().Key;
}
