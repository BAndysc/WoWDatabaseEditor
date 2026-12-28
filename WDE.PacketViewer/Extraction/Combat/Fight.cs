using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A cast of a creature in a fight.</summary>
/// <param name="Spell">the spell</param>
/// <param name="TimeMs">since the beginning of the sniff</param>
/// <param name="Packet">its number</param>
/// <param name="HealthPct">of the creature then</param>
/// <param name="OnSelf">the creature is the target</param>
/// <param name="HasStart">the client was told that the cast begins, not only that it is done. A spell which another one casts has no start</param>
/// <param name="Target">the one it was aimed at, null = nobody, or many</param>
/// <param name="OnCreature">the target is no player</param>
/// <param name="HasBar">it takes time, this is only its start</param>
/// <param name="HitNobody">it missed: the target has no aura of it</param>
/// <param name="Aim">whom it was cast on, next to the one the creature hits with its weapon</param>
/// <param name="HasNoTarget">neither a unit nor a place, and it hit nobody</param>
/// <param name="IsTwice">two events cast it in the same moment</param>
/// <param name="TargetHealthPct">of somebody else, before the cast. null = not known</param>
public readonly record struct FightCast(uint Spell, long TimeMs, int Packet, float? HealthPct, bool OnSelf, bool HasStart = true, string? Target = null,
    bool OnCreature = false, bool HasBar = false, bool HitNobody = false, CastAim Aim = CastAim.Unknown, bool IsTwice = false, bool HasNoTarget = false,
    float? TargetHealthPct = null);

public enum CastAim : byte
{
    /// <summary>It hits nobody with a weapon then, or the cast has no target.</summary>
    Unknown,
    Victim,
    /// <summary>The victim, though others fight with it, too.</summary>
    VictimOfSeveral,
    SomebodyElse
}

/// <summary>A cast right before a fight on a creature with which nobody saw it fighting.</summary>
/// <param name="Caster">its entry</param>
/// <param name="Spell">the spell</param>
/// <param name="Packet">its number</param>
/// <param name="Target">the guid of that creature</param>
/// <param name="FightPacket">the fight begins there</param>
internal readonly record struct BystanderCast(uint Caster, uint Spell, int Packet, string Target, int FightPacket);

/// <summary>How much health it had, in percent.</summary>
public readonly record struct FightHealth(long TimeMs, float Pct);

/// <summary>One fight of one creature, as far as the player saw it.</summary>
public sealed class Fight
{
    public required string Guid { get; init; }
    public required int FirstPacket { get; init; }
    /// <summary>null = it was fighting already when the player came.</summary>
    public required long? StartMs { get; set; }
    /// <summary>It saw its enemy: it can be in a fight of its friends before.</summary>
    internal bool HasReacted { get; set; }
    internal List<BystanderCast> OnBystanders { get; } = [];
    /// <summary>Since when the player saw it.</summary>
    public required long SeenFromMs { get; init; }
    public long EndMs { get; set; }
    /// <summary>Of the dungeon, null = not known.</summary>
    public DungeonModes? Mode { get; init; }
    /// <summary>It left without a death.</summary>
    public bool EndsWithDespawn { get; set; }
    public List<FightCast> Casts { get; } = new();
    /// <summary>What it says to all.</summary>
    public List<SniffEvent> Lines { get; } = new();
    public List<FightEmote> Emotes { get; } = new();
    /// <summary>Every time the player saw that it has less health than before.</summary>
    public List<FightHealth> Health { get; } = new();
    /// <summary>When it saw a new enemy during the fight, the event of the aggro comes again then.</summary>
    public List<long> Reactions { get; } = new();
    /// <summary>The times of all deaths in the sniff of the fight, in order.</summary>
    internal IReadOnlyList<long> DeathsInSniff { get; init; } = [];
}
