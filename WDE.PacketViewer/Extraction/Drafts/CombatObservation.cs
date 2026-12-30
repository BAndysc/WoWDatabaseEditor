using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Drafts;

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
    /// <summary>The same, but only as long as the creature cast something: when it stops with all of its spells, it can be stunned or far from its enemy.</summary>
    public int LongestWhileCasting { get; set; }
    /// <summary>The health of the creature when it cast, in percent.</summary>
    public List<float> Health { get; init; } = new();
    /// <summary>The same, only of the first cast of each fight: the later ones are at less health anyway.</summary>
    public List<float> HealthOfFirst { get; init; } = new();
    /// <summary>The same, only of the casts on itself.</summary>
    public List<float> HealthOnSelf { get; init; } = new();
    /// <summary>The health of the others when it was cast on them, in percent: less than all of it, or the client did not know better.</summary>
    public List<float> HealthOfOthers { get; init; } = new();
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
    /// <summary>The ones on a victim next to the creature.</summary>
    public int InMelee { get; set; }
    /// <summary>Most casts are on somebody next to the creature: an event which waits for a distance would never cast it.</summary>
    public bool IsCastInMelee => InMelee >= EnoughAims && InMelee * 2 > OnOthers;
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

    /// <summary>Everything about one cast but its time.</summary>
    public void Add(in FightCast cast)
    {
        if (cast.IsTwice)
            Twice++;
        if (cast.HealthPct is { } health)
        {
            Health.Add(health);
            if (cast.OnSelf)
                HealthOnSelf.Add(health);
        }
        if (cast.TargetHealthPct is < CombatSpell.Always and var hurt)
            HealthOfOthers.Add(hurt);
        if (cast.OnSelf)
            OnSelf++;
        else
            OnOthers++;
        if (cast.HasNoTarget)
            WithoutTarget++;
        if (cast.OnCreature)
            OnCreatures++;
        if (cast.HasBar)
            WithBar++;
        if (cast.InMelee)
            InMelee++;
        switch (cast.Aim)
        {
            case CastAim.Victim:
                OnVictim++;
                break;
            case CastAim.VictimOfSeveral:
                OnVictim++;
                OnVictimOfSeveral++;
                break;
            case CastAim.SomebodyElse:
                OnOtherEnemy++;
                break;
        }
    }

    /// <summary>In fights which nobody saw beginning: how long they were in sight before the first cast.</summary>
    public List<int> FirstInSight { get; } = [];

    /// <summary>The casts on a target which still had to have the aura of the one before.</summary>
    public int OverOwnAura { get; set; }

    /// <summary>The ones with a cast time.</summary>
    public int WithBar { get; set; }

    public bool IsHeal { get; init; }
    /// <summary>The caster dies of it.</summary>
    public bool IsSuicide { get; init; }
    /// <summary>It can be cast on friends only.</summary>
    public bool IsForFriends { get; init; }
    /// <summary>It can't be cast on anybody but an enemy, though the packets tell only of the creature itself when nobody else was hit.</summary>
    public bool NeedsEnemy { get; init; }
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
    /// <summary>Its aura is for the friends around the creature, and for itself.</summary>
    public bool IsBuffAround { get; init; }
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

    /// <param name="Index">of the first cast</param>
    /// <param name="SinceFlag">in milliseconds</param>
    private readonly record struct AtLateReaction(int Index, int SinceFlag);
    private readonly List<AtLateReaction> atLateReactions = [];

    /// <summary>The last first cast came in the moment in which the creature saw an enemy, but it fought before that.</summary>
    /// <param name="sinceFlag">from the time when it began to fight</param>
    internal void AddAtLateReaction(int sinceFlag) => atLateReactions.Add(new AtLateReaction(First.Count - 1, sinceFlag));

    /// <summary>What it casts at each aggro comes in that moment, too. When the other fights have a timer, it ran already, and the enemy was a new one.</summary>
    internal void ResolveLateReactions()
    {
        if (atLateReactions.Count * 2 <= First.Count)
            foreach (var (index, sinceFlag) in atLateReactions)
                First[index] = sinceFlag;
        atLateReactions.Clear();
    }

    /// <summary>Never cast twice, and always when the creature sees its enemy.</summary>
    public bool BeginsFights(int withinMs) => Repeat.Count == 0 && First.Count > 0 && FirstSinceEnemy.Count(ms => ms > withinMs) * OutliersOf <= First.Count;

    private const int OpeningMs = 5000, LongAfterOpening = 2, OpeningAttackMs = 2000, LongAfterAttackMs = 10_000;
    /// <summary>It gives itself something when it begins to fight, now and then twice. It never came later though the fights went on.</summary>
    public bool IsOnlyInOpenings => Repeat.Count > 0 && First.Count > 0 && LongestWithout >= LongAfterOpening * Repeat.Max() && (OnSelf > OnOthers ? LatestMs <= OpeningMs : IsOpeningAttack);
    /// <summary>An attack of an opening needs more evidence: the enemy could be next to it later, or it has no mana.</summary>
    private bool IsOpeningAttack => LatestMs <= OpeningAttackMs && First.Count >= CombatTimes.ManySamples && LongestWhileCasting >= LongAfterAttackMs;
    /// <summary>From the beginning of a fight to its last cast, the longest one.</summary>
    public int LatestMs { get; set; }

    /// <summary>It was cast again and again, but then a fight went on much longer without it.</summary>
    public bool Stops(int repeatMax) => Repeat.Count > 0 && TimerComparison.IsNeverRepeated(LongestWithout, Math.Max(repeatMax, Repeat.Max()));

    /// <summary>It gives itself an aura which stays, and never did it twice in a fight.</summary>
    public bool IsOncePerFight => IsEndlessAura && OnSelf > OnOthers && Repeat.Count == 0;
}
