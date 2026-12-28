using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What makes a creature cast.</summary>
public enum CombatCast
{
    /// <summary>A timer in combat.</summary>
    Timed,
    Aggro,
    Death,
    Spawn,
    /// <summary>Its own health is low.</summary>
    LowHealth,
    /// <summary>A timer, only when the victim is in the range.</summary>
    Range,
    /// <summary>The health of a friend is low.</summary>
    HurtFriend,
    /// <summary>A friend does not have the aura of the spell.</summary>
    FriendWithoutBuff
}

public enum CombatTarget
{
    Victim,
    Self,
    /// <summary>The one the event found.</summary>
    Friend,
    RandomEnemy,
    RandomEnemyButVictim,
    /// <summary>Only in scripts which are wrong: the event has no such target, so nothing is cast.</summary>
    Nobody
}

public static class CombatTargets
{
    extension(CombatTarget target)
    {
        public bool IsRandom => target is CombatTarget.RandomEnemy or CombatTarget.RandomEnemyButVictim;
    }
}

/// <summary>A spell a creature casts in combat, ready to be written. Times in milliseconds.</summary>
public sealed record CombatSpell
{
    public required uint Spell { get; init; }
    public CombatCast Cast { get; init; }
    public CombatTarget Target { get; init; }
    public int FirstMin { get; init; }
    public int FirstMax { get; init; }
    /// <summary>0 = only once in a fight.</summary>
    public int RepeatMin { get; init; }
    public int RepeatMax { get; init; }
    /// <summary>Of its own, or of the friend.</summary>
    public int HealthPct { get; init; }
    /// <summary>The health must not be less, 0 = any.</summary>
    public int HealthMinPct { get; init; }
    public int RangeMin { get; init; }
    public int RangeMax { get; init; }
    /// <summary>What a caster does instead of melee: it stays away from the victim.</summary>
    public bool IsMainSpell { get; init; }
    /// <summary>In percent.</summary>
    public int Chance { get; init; } = Always;
    public const int Always = 100;
    /// <summary>Not on a target which has the aura of the spell.</summary>
    public bool NeedsNoAura { get; init; }
    /// <summary>Of the random targets.</summary>
    public bool OnlyPlayers { get; init; }
    /// <summary>It is for the closest creature of this entry, and not for an enemy.</summary>
    public uint? OnCreature { get; init; }
    /// <summary>At once, without its cast time.</summary>
    public bool IsTriggered { get; init; }
    /// <summary>The target casts it, and not the creature.</summary>
    public bool IsByTarget { get; init; }
    /// <summary>The other cast flags of the script system of the core.</summary>
    public int CastFlags { get; init; }
    /// <summary>What the creature says with it.</summary>
    public IReadOnlyList<SceneStep> Lines { get; init; } = [];
    /// <summary>The difficulties of the dungeon in which it is cast, None = in all of them.</summary>
    public DungeonModes OnlyIn { get; init; }
}

/// <summary>How a script of the database casts a spell.</summary>
public sealed record CombatPrecedent(uint Entry, CombatSpell Cast);

/// <summary>A heal which a creature casts when it is hurt, and also for its friends: two events of a script.</summary>
public sealed record HealSides(CombatObservation OnItself, CombatObservation OnFriends);

/// <summary>All casts of one spell by the creatures of one entry.</summary>
public sealed class CombatObservation
{
    public required uint Spell { get; init; }
    /// <summary>From the beginning of a fight to the first cast.</summary>
    public List<int> First { get; init; } = new();
    public List<int> Repeat { get; init; } = new();
    /// <summary>The longest time a fight went on after a cast without another one.</summary>
    public int LongestWithout { get; set; }
    /// <summary>The health of the creature when it cast, in percent.</summary>
    public List<float> Health { get; init; } = new();
    /// <summary>The same, only of the casts on itself.</summary>
    public List<float> HealthOnSelf { get; init; } = new();
    /// <summary>Null = one event can make all casts.</summary>
    public HealSides? Sides { get; set; }
    /// <summary>The least health it had in each fight long before the first cast: the health was no reason to cast yet.</summary>
    public List<float> HealthBefore { get; init; } = new();

    /// <summary>A hit can come a little later than the health in the packets.</summary>
    private const float HealthInaccuracy = 2.5f;

    /// <returns>in how many fights it had less health than that long before it cast, 0 = not in most of them</returns>
    public int FightsWithLessHealthBefore(int pct) => HealthBefore.Count(h => h < pct - HealthInaccuracy) is var count && count * 2 > HealthBefore.Count ? count : 0;
    public int OnSelf { get; set; }
    public int OnOthers { get; set; }
    /// <summary>The ones of the others which have no target at all: the spell needs none, so nothing tells on whom the script casts it.</summary>
    public int WithoutTarget { get; set; }
    /// <summary>The casts which surely were not on the creature itself.</summary>
    public int SurelyOnOthers => OnOthers - WithoutTarget;
    /// <summary>The ones of the others which are no players.</summary>
    public int OnCreatures { get; set; }
    /// <summary>Of the casts whose target is known, and the one which the creature hits with its weapon then.</summary>
    public int OnVictim { get; set; }
    /// <summary>The ones of them when others fought with it, too.</summary>
    public int OnVictimOfSeveral { get; set; }
    public int OnOtherEnemy { get; set; }
    /// <summary>The casts which came twice in the same moment.</summary>
    public int Twice { get; set; }
    /// <summary>Most casts come in pairs: two events do it.</summary>
    public bool IsTwice => Twice * 2 > OnSelf + OnOthers;

    private const int EnoughOnSelf = 3, EnoughOnFriends = 2;
    /// <summary>It heals itself only when it is hurt, and others when it is not: one timer or one health can't tell both.</summary>
    public bool HasSides => IsHeal && !IsAroundCaster && HealthOnSelf.Count >= EnoughOnSelf && SurelyOnOthers >= EnoughOnFriends && HealthOnSelf.Max() <= CombatPlanner.LowHealthPct;

    private const int EnoughAims = 3;
    /// <summary>By chance a random one of two is so often the same one in one of 64 times.</summary>
    private const int EnoughOfSeveral = 6;
    /// <summary>One of so many casts on somebody else is a new victim, and not a random target.</summary>
    private const int SeldomOnOthers = 20;

    /// <summary>It is cast on others than the victim, more than a mistake or two.</summary>
    public bool IsOnRandomEnemy => !IsForFriends && !IsAroundCaster && OnOtherEnemy >= EnoughAims && OnOtherEnemy * 3 >= OnOtherEnemy + OnVictim;
    /// <summary>Never on the victim.</summary>
    public bool IsNeverOnVictim => IsOnRandomEnemy && OnVictim == 0;
    /// <summary>There were others, but it was never cast on them.</summary>
    public bool IsOnlyOnVictim => OnOtherEnemy * SeldomOnOthers <= OnVictimOfSeveral && OnVictimOfSeveral >= EnoughOfSeveral;

    /// <summary>The casts on a target which still had to have the aura of the one before.</summary>
    public int OverOwnAura { get; set; }

    /// <summary>The ones with a cast time.</summary>
    public int WithBar { get; set; }

    public bool IsHeal { get; init; }
    /// <summary>It can be cast on friends only.</summary>
    public bool IsForFriends { get; init; }
    /// <summary>It needs no target: it hits what is around the creature, or the creature itself.</summary>
    public bool IsAroundCaster { get; init; }
    /// <summary>Damage to one enemy which is not next to the creature.</summary>
    public bool IsShot { get; init; }
    public bool IsRangedAttack { get; init; }
    public SpellRange? Range { get; init; }
    /// <summary>The fights with a cast, and the ones which were long enough and had none.</summary>
    public int FightsWith { get; set; }
    public int FightsWithout { get; set; }
    /// <summary>How long the fights without a cast were.</summary>
    public List<int> WithoutMs { get; init; } = new();
    /// <summary>The same, only of the fights whose beginning was seen.</summary>
    public int WholeFightsWith { get; set; }
    public List<int> WholeWithoutMs { get; init; } = new();
    /// <summary>0 = it has none, or it never ends.</summary>
    public int DurationMs { get; init; }
    /// <summary>The creature has it once, and until the end of the fight.</summary>
    public bool IsEndlessAura { get; init; }

    /// <summary>One of so many can be an accident: the creature was busy.</summary>
    private const int OutliersOf = 10;
    private readonly List<int> sinceEnemy = new();
    /// <summary>From the last time it saw a new enemy to the first cast: that is not always the beginning of the fight.</summary>
    public IReadOnlyList<int> FirstSinceEnemy => sinceEnemy.Count == First.Count ? sinceEnemy : First;

    public void AddFirst(int sinceStart, int sinceNewEnemy)
    {
        First.Add(sinceStart);
        sinceEnemy.Add(sinceNewEnemy);
    }

    /// <summary>Never cast twice, and always when the creature sees its enemy.</summary>
    public bool BeginsFights(int withinMs) => Repeat.Count == 0 && First.Count > 0 && FirstSinceEnemy.Count(ms => ms > withinMs) * OutliersOf <= First.Count;

    /// <summary>It was cast again and again, but then a fight went on much longer without it.</summary>
    public bool Stops(int repeatMax) => Repeat.Count > 0 && TimerComparison.IsNeverRepeated(LongestWithout, Math.Max(repeatMax, Repeat.Max()));

    /// <summary>It gives itself an aura which stays, and never did it twice in a fight.</summary>
    public bool IsOncePerFight => IsEndlessAura && OnSelf > OnOthers && Repeat.Count == 0;
}

/// <summary>
/// Makes a script out of observed casts. A sniff shows only a few short fights: many spells are seen once per fight, and
/// what made the creature cast can't be seen at all. So the scripts of other creatures with the same spell help: how it is
/// cast is taken from them, unless the sniff shows something else.
/// </summary>
public static class CombatPlanner
{
    private const int EnoughSamples = 3;
    /// <summary>With so many samples the extreme ones are left out.</summary>
    private const int ManySamples = 5;
    /// <summary>The part of the shortest time which can be guessed to be too long.</summary>
    private const int MaxUnseen = 3;
    /// <summary>One of so many can be wrong.</summary>
    private const int OutliersOf = 10;
    /// <summary>Of a spell which was seen once per fight: half of the spells in curated scripts repeat within these.</summary>
    private const int UsualRepeatMin = 9000, UsualRepeatMax = 20000;
    /// <summary>A fight which went on so long without another cast: the spell is cast once.</summary>
    private const int SurelyOnce = 60000;
    /// <summary>A longer aura is rather there all the time.</summary>
    private const int LongestAura = 120000;
    private const int AggroMs = 1000;
    private const int ShortestRepeat = 1000;
    public const int LowHealthPct = 55;
    /// <summary>A timer rarely ends right then: what comes only with so little health is made by it.</summary>
    public const int NearDeathPct = 5;
    /// <summary>In the update in which the fight begins.</summary>
    private const int AtOnceMs = 100;
    private const int UsualHurtPct = 50;
    /// <summary>A caster which repeats a spell so soon does nothing else.</summary>
    private const int MainSpellMs = 4500;
    private const int MainSpellRange = 40;
    /// <summary>An enemy is in melee range by then.</summary>
    private const int ReachesEnemyMs = 6000;
    private const int MeleeRange = 5;
    private const int BowRange = 30;

    /// <returns>one event, or two for a heal of itself and of friends</returns>
    public static IEnumerable<CombatSpell> PlanAll(CombatObservation seen, IReadOnlyList<CombatPrecedent> precedents, List<string> notes, string name)
    {
        if (seen.Sides is not { } sides)
            return [Plan(seen, precedents, notes, name)];
        notes.Add($"{name}: {sides.OnItself.OnSelf} casts on itself, never above {sides.OnItself.Health.Max():0}% health, and {sides.OnFriends.OnOthers} on others: the draft has an event for each");
        var ofFriends = precedents.ToLookup(p => p.Cast.Cast == CombatCast.HurtFriend);
        return [Plan(sides.OnItself, [.. ofFriends[false]], notes, name), Plan(sides.OnFriends, [.. ofFriends[true]], notes, name)];
    }

    public static CombatSpell Plan(CombatObservation seen, IReadOnlyList<CombatPrecedent> precedents, List<string> notes, string name)
    {
        var groups = precedents.GroupBy(p => p.Cast.Cast).Where(g => Fits(g.Key, g.ToList(), seen)).OrderByDescending(g => g.Select(p => p.Entry).Distinct().Count()).ToList();
        var likeThis = groups.Count > 0 ? groups[0].Select(p => p.Cast).ToList() : null;
        var cast = likeThis?[0].Cast ?? Guess(seen);
        var isFromAfar = IsFromAfar(seen);
        var isMain = likeThis == null && cast == CombatCast.Range && !isFromAfar;
        var target = cast switch
        {
            CombatCast.HurtFriend or CombatCast.FriendWithoutBuff => CombatTarget.Friend,
            _ when seen.IsAroundCaster || seen.OnSelf + seen.WithoutTarget > seen.SurelyOnOthers => CombatTarget.Self,
            _ when seen.IsOnRandomEnemy => seen.IsNeverOnVictim ? CombatTarget.RandomEnemyButVictim : CombatTarget.RandomEnemy,
            _ when seen.IsOnlyOnVictim => CombatTarget.Victim,
            _ when likeThis != null && MostFrequent(likeThis.Select(p => p.Target)) is var like && (like != CombatTarget.Self || seen.OnOthers == 0) => like,
            _ => CombatTarget.Victim
        };

        var (firstMin, firstMax) = cast is CombatCast.Timed ? First(seen, likeThis) : default;
        var (repeatMin, repeatMax) = cast is CombatCast.Aggro or CombatCast.Death or CombatCast.Spawn ? default : Repeats(seen, likeThis, cast, notes, name);
        if (repeatMax > 0) // 0 = only once
            repeatMin = Math.Max(repeatMin, ShortestRepeat);
        var comesUntil = cast == CombatCast.Aggro ? AggroMs : firstMax;
        var chance = cast is CombatCast.Timed or CombatCast.Aggro ? ChanceOf(seen, comesUntil, cast == CombatCast.Aggro) : CombatSpell.Always;
        if (chance != CombatSpell.Always)
            notes.Add($"{name}: only {seen.FightsWith} of {seen.FightsWith + seen.WithoutMs.Count(ms => TimerComparison.IsOver(ms, comesUntil))} fights which " +
                "were long enough had it. The chance stands for that, the reason can be another one: a distance, the health");
        else if (cast == CombatCast.Timed && seen.FightsWithout >= EnoughSamples && seen.FightsWithout > seen.FightsWith)
            notes.Add($"{name}: only {seen.FightsWith} of {seen.FightsWith + seen.FightsWithout} fights had it: it may need a chance, a later first cast or a condition");
        if (repeatMax > 0 && chance == CombatSpell.Always && seen.Stops(repeatMax))
            notes.Add($"{name}: it stopped. A fight went on for {seen.LongestWithout.Seconds()} after its last cast: rather it belongs to a phase of the fight, or to a condition");
        if (seen.IsTwice)
            notes.Add($"{name}: cast twice in the same moment, {seen.Twice} of {seen.OnSelf + seen.OnOthers} times. The draft does it once: add the same event again if that is meant");
        if (target == CombatTarget.Victim && seen is { OnVictim: 0, OnOtherEnemy: > 0 })
            notes.Add($"{name}: the {seen.OnOtherEnemy} cast(s) whose target is known were not on the victim, too few to be sure: perhaps it is for a random enemy");
        if (likeThis != null)
            notes.Add($"{name}: cast like in the scripts of {groups[0].Select(p => p.Entry).Distinct().Count()} other creature(s)");

        // (some scripts let shooters shoot only when the enemy is next to them)
        var isShotNextToIt = likeThis != null && seen is { IsShot: true, Range.Max: >= BowRange } && Median(likeThis.Select(p => p.RangeMax)) <= MeleeRange;
        var (rangeMin, rangeMax) = cast != CombatCast.Range ? (0, 0) : InReach(seen.Range, likeThis != null && !isShotNextToIt
            ? (Median(likeThis.Select(p => p.RangeMin)), Median(likeThis.Select(p => p.RangeMax)))
            : (isFromAfar ? MeleeRange : 0, isFromAfar ? BowRange : MainSpellRange));

        var healthPct = cast switch
        {
            CombatCast.LowHealth => BelowUnused(likeThis != null ? Median(likeThis.Select(p => p.HealthPct)) : HealthOf(seen), seen),
            CombatCast.HurtFriend => likeThis != null && Median(likeThis.Select(p => p.HealthPct)) is > 0 and var pct ? pct : UsualHurtPct,
            _ => 0
        };
        if (cast == CombatCast.LowHealth && seen.FightsWithLessHealthBefore(healthPct) is > 0 and var waited)
            notes.Add($"{name}: in {waited} fights it had down to {seen.HealthBefore.Min():0}% health for a while and did not cast yet. " +
                "So the health alone does not start it: rather it is a step which comes some time after (the creature is defeated, then it heals), " +
                "see what else happens then with sniff_events");

        return new CombatSpell
        {
            Spell = seen.Spell, Cast = cast, Target = target, FirstMin = firstMin, FirstMax = firstMax, RepeatMin = repeatMin, RepeatMax = repeatMax,
            HealthPct = healthPct,
            RangeMin = rangeMin,
            RangeMax = rangeMax,
            IsMainSpell = isMain || likeThis?.Count(p => p.IsMainSpell) * 2 > likeThis?.Count,
            Chance = chance,
            // (the scripts of the others can have more to say than what fits this creature)
            NeedsNoAura = seen.OverOwnAura == 0 && likeThis != null && MostFrequent(likeThis.Select(p => p.NeedsNoAura)),
            OnlyPlayers = target.IsRandom && seen.OnCreatures == 0 && likeThis != null && MostFrequent(likeThis.Select(p => p.OnlyPlayers)),
            CastFlags = likeThis != null ? MostFrequent(likeThis.Select(p => p.CastFlags)) : 0
        };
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
        if (seen.WholeFightsWith >= EnoughSamples && seen.WholeFightsWith >= missedWhole)
            return CombatSpell.Always;
        var (with, missed) = onlyWhole ? (seen.WholeFightsWith, missedWhole) : (seen.FightsWith, seen.WithoutMs.Count(ms => TimerComparison.IsOver(ms, firstMax)));
        return missed >= EnoughSamples && missed > with && with > 0
            ? Math.Max(step, (int)Math.Round((double)CombatSpell.Always * with / (with + missed) / step) * step) : CombatSpell.Always;
    }

    /// <summary>The scripts of the others say something else than what the sniff shows of this creature.</summary>
    private static bool Fits(CombatCast cast, List<CombatPrecedent> precedents, CombatObservation seen) => cast switch
    {
        CombatCast.Death or CombatCast.Spawn => false,
        CombatCast.Aggro => seen.Repeat.Count == 0 && (seen.First.Count == 0 || seen.BeginsFights(2 * AggroMs)),
        CombatCast.LowHealth => seen.Health.Count == 0 || seen.Health.Max() <= Median(precedents.Select(p => p.Cast.HealthPct)) + 5,
        CombatCast.HurtFriend or CombatCast.FriendWithoutBuff => !seen.IsAroundCaster,
        // it would cast as soon as the enemy is there, not only later
        // each of many fights begins with it, no matter how far away the enemy is
        CombatCast.Range when seen.First.Count >= ManySamples && seen.FightsWithout == 0 && seen.BeginsFights(AggroMs) => false,
        CombatCast.Range => seen.First.Count < 2 || seen.First.Min() <= ReachesEnemyMs || Median(precedents.Select(p => p.Cast.RangeMin)) > MeleeRange,
        _ => !IsFromAfar(seen) && !IsOfLowHealth(seen)
    };

    /// <summary>From farther away the cast would only fail.</summary>
    private static (int min, int max) InReach(SpellRange? range, (int min, int max) usual)
    {
        if (range is not { Max: > 0 } reach)
            return usual;
        var (min, max) = (Math.Max(usual.min, (int)MathF.Ceiling(reach.Min)), Math.Min(usual.max, (int)reach.Max));
        return min < max ? (min, max) : ((int)MathF.Ceiling(reach.Min), (int)reach.Max);
    }

    /// <summary>Most of the fights have no shot: the enemy was next to it.</summary>
    private static bool IsFromAfar(CombatObservation seen) => seen.IsRangedAttack && seen.FightsWithout >= EnoughSamples && seen.FightsWithout > seen.FightsWith;

    /// <summary>A timer casts at any health.</summary>
    private static bool IsOfLowHealth(CombatObservation seen) => IsNearDeath(seen) || seen.Health.Count >= EnoughSamples && seen.Health.Max() <= LowHealthPct
        && (seen.OnSelf > seen.OnOthers || IsAtOneHealth(seen) || IsMissedByLongFight(seen));

    /// <summary>(without health it lives on for a scene, or it is shielded and goes on fighting: that tells nothing)</summary>
    private static bool IsNearDeath(CombatObservation seen) => seen.Repeat.Count == 0 && seen.Health.Count > 0 && seen.Health.Max() is > 0 and <= NearDeathPct;

    /// <summary>One fight went on so much longer without the cast that a timer had to make it.</summary>
    private const int MuchLonger = 4;

    private static bool IsMissedByLongFight(CombatObservation seen) => seen.Repeat.Count == 0 && seen.First.Count > 0
        && seen.WithoutMs.Exists(ms => ms >= UsualRepeatMax && ms >= MuchLonger * seen.First.Max());

    /// <summary>In percent of its health.</summary>
    private const int SameHealth = 10;

    /// <summary>Once in each fight and always at about the same health, after very different times.</summary>
    private static bool IsAtOneHealth(CombatObservation seen) => seen.Repeat.Count == 0 && seen.Health.Count >= ManySamples && seen.Health.Max() - seen.Health.Min() <= SameHealth &&
                                                                 seen.First.Count >= ManySamples && seen.First.Max() * 2 >= seen.First.Min() * 3;

    private static CombatCast Guess(CombatObservation seen)
    {
        if (IsFromAfar(seen))
            return CombatCast.Range;
        if (seen is { IsHeal: true, OnOthers: 0 } && IsOfLowHealth(seen))
            return CombatCast.LowHealth;
        if (seen.IsForFriends && !seen.IsAroundCaster && (seen.IsHeal || seen.OnOthers > seen.OnSelf))
            return seen.IsHeal ? CombatCast.HurtFriend : CombatCast.FriendWithoutBuff;
        if (seen.IsShot && seen.Repeat.Count > 1 && Median(seen.Repeat) <= MainSpellMs)
            return CombatCast.Range;
        if (IsOfLowHealth(seen) || seen.IsHeal && seen.Health.Count > 0 && seen.Health.Max() <= LowHealthPct && seen.OnSelf > seen.OnOthers)
            return CombatCast.LowHealth;
        if (seen.IsOncePerFight && seen.First.Count > 0 && seen.First.Max() <= 2 * AggroMs)
            return CombatCast.Aggro;
        if (seen.BeginsFights(AggroMs) && (seen.First.Count >= EnoughSamples || seen.LongestWithout >= UsualRepeatMin))
            return CombatCast.Aggro;
        // (in curated scripts most spells without a range which come at once are of the aggro, but attacks come again)
        if (seen is { IsShot: false, FightsWithout: 0, Range.Max: <= 0 } && seen.BeginsFights(AtOnceMs))
            return CombatCast.Aggro;
        return CombatCast.Timed;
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

    private static int HealthOf(CombatObservation seen) => (int)MathF.Ceiling(seen.Health.Max() / HealthStep) * HealthStep;

    private static TimeRange First(CombatObservation seen, List<CombatSpell>? likeThis)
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

    private static TimeRange Repeats(CombatObservation seen, List<CombatSpell>? likeThis, CombatCast cast, List<string> notes, string name)
    {
        var (min, max) = seen.Repeat.Count > 0 ? Range(seen.Repeat) : default;
        if (seen.Repeat.Count >= EnoughSamples)
            return new TimeRange(min, max);
        if (seen.IsOncePerFight)
            return default;
        // on itself it is not cast again while the aura is still there
        var aura = seen.OnSelf > seen.OnOthers ? Math.Min(seen.DurationMs, LongestAura) : 0;
        if (likeThis != null)
        {
            var (likeMin, likeMax) = (Median(likeThis.Select(p => p.RepeatMin)), Median(likeThis.Select(p => p.RepeatMax)));
            if (likeMax == 0)
                return Wider(min, max);
            if (seen.Repeat.Count > 0)
                return new TimeRange(Math.Min(min, likeMin), Math.Max(max, likeMax));
            // the others cast it more often than this creature
            if (likeMax >= aura && !TimerComparison.IsNeverRepeated(seen.LongestWithout, likeMax))
            {
                notes.Add($"{name}: no second cast in a fight was seen, the repeat time is the one of the other scripts");
                return new TimeRange(likeMin, likeMax);
            }
        }
        if (seen.Repeat.Count > 0)
            return Wider(min, max);
        if (cast == CombatCast.LowHealth || seen.LongestWithout >= SurelyOnce)
            return default;
        notes.Add($"{name}: no second cast in a fight was seen, the repeat time is a guess");
        if (cast == CombatCast.Timed && seen.Health.Count > 0 && seen.Health.Max() <= LowHealthPct)
            notes.Add($"{name}: cast only at {(seen.Health.Min() == seen.Health.Max() ? "" : $"{seen.Health.Min():0.#} - ")}{seen.Health.Max():0.#}% health. " +
                "The draft has a timer, but perhaps the health starts it: a health event, or a scene");
        // not before what was seen without it, and not while its aura is still there
        var from = Round(Math.Max(Math.Max(UsualRepeatMin, seen.LongestWithout), Math.Max(aura, Math.Min(seen.DurationMs, SurelyOnce))), true);
        return new TimeRange(from, Math.Max(UsualRepeatMax, from * 3 / 2));
    }

    private static TimeRange Wider(int min, int max) => new(Round(min * 3 / 4, false), Round(max * 5 / 4, true));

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
        // the shortest one of a few is not the shortest there is: evenly spread times go on that far on average
        var unseen = sorted.Count > 1 ? Math.Min((max - min) / (sorted.Count - 1), min / MaxUnseen) : 0;
        return new TimeRange(Round(min - unseen, false), Round(max, true));
    }

    private static int Round(int ms, bool up) => up ? TimeRounding.Up(ms) : TimeRounding.Down(ms);

    private static int Median(IEnumerable<int> values)
    {
        var sorted = values.Order().ToList();
        return sorted[sorted.Count / 2];
    }

    private static T MostFrequent<T>(IEnumerable<T> values) => values.GroupBy(v => v).OrderByDescending(g => g.Count()).First().Key;
}
