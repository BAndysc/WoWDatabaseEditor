using System.Collections.Generic;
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

/// <param name="After">from the beginning of the cast</param>
/// <param name="Line">with the other ones it says instead</param>
public sealed record LaterLine(TimeRange After, SceneStep Line);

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
    /// <summary>How far the spell itself reaches in yards, 0 = unknown.</summary>
    public int Reach { get; init; }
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
    /// <summary>What it says some time after it began to cast, null = nothing.</summary>
    public LaterLine? Later { get; init; }
    /// <summary>The difficulties of the dungeon in which it is cast, None = in all of them.</summary>
    public DungeonModes OnlyIn { get; init; }
}

/// <summary>How a script of the database casts a spell.</summary>
public sealed record CombatPrecedent(uint Entry, CombatSpell Cast);
