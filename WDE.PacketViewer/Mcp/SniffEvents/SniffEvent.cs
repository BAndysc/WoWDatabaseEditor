using System;
using System.Collections.Generic;
using WDE.PacketViewer.Extraction;
using WDE.QueryGenerators.Base;
using WDE.Common.Database;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>What a creature looked like when it came in sight: the values which its template or addon can hold.</summary>
public sealed class SniffCreatureState
{
    public DateTime Time { get; init; }
    public int Packet { get; init; }
    public uint Emote { get; init; }
    public uint Mount { get; init; }
    public byte StandState { get; init; }
    public byte VisFlags { get; init; }
    public byte AnimTier { get; init; }
    public byte Sheath { get; init; }
    public byte PvP { get; init; }
    public List<uint> Auras { get; } = new();

    /// <summary>What it did each time when it came into sight. The first time can be only a moment, e.g. a step of its path.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public UsualValue Emotes { get; } = new();
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public UsualValue StandStates { get; } = new();
}

/// <summary>One thing that happened in the sniff. Only the fields that matter for the event type are set.</summary>
public sealed class SniffEvent
{
    /// <summary>It tells that a creature of the entry fights.</summary>
    public bool IsFightOf(uint entry) => Entry == entry && Type is SniffEventType.CombatEnter or SniffEventType.AiReaction;

    /// <summary>The cast was aimed at the object, or hit it.</summary>
    /// <param name="guid">of the object</param>
    public bool IsOn(string guid) => Target == guid || Targets?.Contains(guid) == true;

    public int Packet { get; set; }
    public long TimeMs { get; set; }
    public required SniffEventType Type { get; set; }
    public int? Map { get; set; }
    public string? Guid { get; set; }
    public uint? Entry { get; set; }
    public UniversalHighGuid? ObjectType { get; set; }
    public SniffEvent WithPoints(List<float[]>? points)
    {
        var copy = (SniffEvent)MemberwiseClone();
        copy.Points = points;
        return copy;
    }

    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public bool IsOfCreature => ObjectType is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle;
    /// <summary>Of a gossip option: the player wants to train, to buy, to fly...</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public bool IsOfService { get; set; }
    public string? Text { get; set; }
    /// <summary>Said in a language which the player does not speak: the client got random words, not the text.</summary>
    public string? UnclearText { get; set; }
    public int? ChatType { get; set; }
    public int? Language { get; set; }
    public int? Emote { get; set; }
    public uint? Sound { get; set; }
    /// <summary>In a dungeon the one of the normal difficulty, which scripts cast.</summary>
    public uint? Spell { get; set; }
    /// <summary>The spell in the packet, when it is the one of another difficulty for <see cref="Spell"/>: the core chooses it.</summary>
    public uint? SpellOfDifficulty { get; set; }
    public uint? CastTimeMs { get; set; }
    /// <summary>true = an aura or another spell made the creature cast, not its script.</summary>
    public bool? Triggered { get; set; }
    /// <summary>The spell in the sniff which made it cast this one. Only new clients (since 7.x) are told.</summary>
    public uint? TriggeredBy { get; set; }
    /// <summary>true = the creature was in combat when it did it.</summary>
    public bool? InCombat { get; set; }
    /// <summary>true = the player who controls the creature cast it, e.g. who drives the vehicle.</summary>
    public bool? ByPlayer { get; set; }
    /// <summary>true = another player than the one of the sniff cast it.</summary>
    public bool? IsOfStranger { get; set; }
    /// <summary>true = the player controls the creature, but did not ask for the cast: a script makes it.</summary>
    public bool? WhileControlled { get; set; }
    /// <summary>Of the beginning and the end of a fight and of changes of its fields: how far away the player was, null = not known.</summary>
    public float? YardsToPlayer { get; set; }
    /// <summary>The health of the creature when it cast or spoke.</summary>
    public float? HealthPct { get; set; }
    /// <summary>The health of the creature which is the target of the cast, when it is another one.</summary>
    public float? TargetHealthPct { get; set; }
    public string? Target { get; set; }
    public List<string>? Targets { get; set; }
    /// <summary>true = the cast missed its target, or was resisted.</summary>
    public bool? HitNobody { get; set; }
    public float[]? Position { get; set; }
    public float? Orientation { get; set; }
    /// <summary>Of a move: where it starts, the points go on from there.</summary>
    public float[]? From { get; set; }
    public List<float[]>? Points { get; set; }
    /// <summary>true = the move is a flight or a curve.</summary>
    public bool? Smooth { get; set; }
    /// <summary>The move is a fall: the server makes it when nothing carries the creature any more.</summary>
    public bool? Falls { get; set; }
    public List<uint>? Waits { get; set; }
    /// <summary>Of a move: until it is there, with its pauses.</summary>
    public uint? DurationMs { get; set; }
    /// <summary>Of a move: so long it stood still or fought on the way.</summary>
    public uint? PausesMs { get; set; }
    /// <summary>Of a move: all its places are offsets from this ship, elevator or vehicle. null = they are places of the map.</summary>
    public string? Transport { get; set; }
    public uint? Quest { get; set; }
    public List<uint>? Quests { get; set; }
    public uint? Id { get; set; }
    public uint? TextId { get; set; }
    public uint? OptionId { get; set; }
    /// <summary>Of a gossip option: the server closes the window then. null = it does not.</summary>
    public bool? ClosesWindow { get; set; }
    public List<string>? Options { get; set; }
    public uint? Count { get; set; }
    public uint? Required { get; set; }
    /// <summary>Of a jump: the gravity.</summary>
    public double? Value { get; set; }
    public double? OldValue { get; set; }
    /// <summary>What it holds in its hands from now on.</summary>
    public EquipmentItems? Equipment { get; set; }
    /// <summary>All phases of the player from now on.</summary>
    public List<uint>? Phases { get; set; }
    public List<uint>? PhasesAdded { get; set; }
    public List<uint>? PhasesRemoved { get; set; }
    /// <summary>What a creature channels already when it comes into sight.</summary>
    public SniffChannelling? Channels { get; set; }
}

/// <summary>A creature channels a spell.</summary>
/// <param name="Spell">the spell</param>
/// <param name="Target">the entry of the first target, 0 = a player, null = none, or itself</param>
/// <param name="TargetGuid">the creature itself, null = no creature</param>
public readonly record struct SniffChannelling(uint Spell, uint? Target, string? TargetGuid = null);

/// <param name="Faction">0 = the sniff doesn't tell</param>
/// <param name="NpcFlags">the flags which the player was shown: the server leaves some of them out, e.g. of trainers of other classes</param>
/// <param name="Equipment">what it holds</param>
/// <param name="SpeedWalk">1 = 2.5 yards per second, 0 = the sniff doesn't tell</param>
/// <param name="SpeedRun">1 = 7 yards per second, 0 = the sniff doesn't tell</param>
/// <param name="IsMounted">the speeds are the ones of its mount</param>
/// <param name="UnitFlags">all, also the ones of the moment such as being in combat</param>
public sealed record SniffCreatureLook(uint Faction, uint NpcFlags, EquipmentItems Equipment, float SpeedWalk, float SpeedRun, bool IsMounted = false, GameDefines.UnitFlags UnitFlags = 0);

/// <summary>How a creature moves.</summary>
/// <param name="Flies">it doesn't fall</param>
/// <param name="IsRooted">it can't leave its place</param>
public readonly record struct SniffMoveState(bool Flies, bool IsRooted);

/// <summary>An object came into sight.</summary>
/// <param name="Map">the id</param>
/// <param name="Distance">to the player, along the ground</param>
public readonly record struct FirstSight(int Map, float Distance);

public static class SniffObjectExtensions
{
    /// <summary>The creature which summoned the ones of the entry.</summary>
    /// <returns>null = nobody, a player, or the sniff does not tell</returns>
    public static uint? SummonerOf(this IReadOnlyDictionary<string, SniffObjectInfo> objects, uint entry)
    {
        foreach (var info in objects.Values)
            if (info.Entry == entry && info.SummonedBy is { } by && objects.TryGetValue(by, out var summoner) && summoner is { IsCreature: true, Entry: not 0 })
                return summoner.Entry;
        return null;
    }
}

/// <summary>A button on the bar of a creature which the player controls.</summary>
/// <param name="Slot">the first one is 0</param>
/// <param name="Spell">which it casts</param>
public readonly record struct SniffBarSpell(int Slot, uint Spell)
{
    /// <summary>The first one with the button.</summary>
    public int Packet { get; init; }

    public bool Equals(SniffBarSpell other) => Slot == other.Slot && Spell == other.Spell;
    public override int GetHashCode() => System.HashCode.Combine(Slot, Spell);
}

public sealed class SniffObjectInfo
{
    public string Guid { get; set; } = "";
    public uint Entry { get; set; }
    public UniversalHighGuid ObjectType { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public bool IsCreature => ObjectType is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle;
    public int? Map { get; set; }
    public int FirstPacket { get; set; }
    public int LastPacket { get; set; }
    public int? DespawnPacket { get; set; }
    /// <summary>Null = it lives, as far as it was seen.</summary>
    public int? DeathPacket { get; set; }
    /// <summary>From then on another one of its spawn can be there: a corpse does not count.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public int LastAlivePacket => DeathPacket ?? DespawnPacket ?? LastPacket;
    /// <summary>true = created by a spawn (summon, respawn) while in sight, false = was already there (came in range)</summary>
    public bool Spawned { get; set; }
    /// <summary>It fought already when it came into sight the first time, or was hurt and went on soon: it can be far from its home.</summary>
    public bool FoughtAtFirst { get; set; }
    /// <summary>It was a corpse when it came into sight the first time: it can have died far from its home.</summary>
    public bool WasDeadAtFirst { get; set; }
    public float[]? FirstPosition { get; set; }
    public float? FirstOrientation { get; set; }
    /// <summary>Where it stood when it came into sight again after such a fight, null = nobody saw it then.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public SniffHome? AfterFight { get; set; }
    /// <summary>It appeared above its place and fell down, e.g. a corpse of a dragon. null = its first move was no fall, or it was shot down.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public float[]? LandedAt { get => DeathPacket == null ? field : null; set; }
    /// <summary>The first place which tells something about its home.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public float[]? HomePosition => AfterFight?.Position ?? LandedAt ?? FirstPosition;
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public float? HomeOrientation => AfterFight?.Orientation ?? FirstOrientation;
    public long? Faction { get; set; }
    public long? NpcFlags { get; set; }
    public long? DisplayId { get; set; }
    public SniffEventCounts EventCounts { get; } = new();
    /// <summary>The phases it can be in: it appeared or disappeared together with them. Null = nothing tells that it is phased.</summary>
    public List<uint>? Phases { get; set; }
    /// <summary>Set by a spell or by another unit: the creature is a summon.</summary>
    public string? SummonedBy { get; set; }
    public bool SummonedByPlayer { get; set; }
    public bool IsSummon => SummonedBy != null || CreatedBySpell > 0;
    public uint? CreatedBySpell { get; set; }
    public float[]? Rotation { get; set; }
    public byte? GameObjectState { get; set; }
    /// <summary>It sat on a vehicle (or a transport) when it came in sight.</summary>
    public bool IsPassenger { get; set; }
    /// <summary>The creature it sat on when it came in sight, null = none.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public UniversalGuid? RidesOn { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public int RideSeat { get; set; }
    /// <summary>The seats which it has as a vehicle, null = it is none.</summary>
    public uint? VehicleId { get; set; }
    /// <summary>The buttons which the player got with the control over it, each once.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public List<SniffBarSpell> BarSpells { get; } = [];
    /// <summary>When a player steered it or had it under a charm, in the order of time.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public List<ControlledTime> Controlled { get; } = [];
    public bool IsControlledAt(long timeMs) => Controlled.Exists(c => c.Contains(timeMs));
    /// <summary>Of a creature, when it came into sight for the first time.</summary>
    public SniffMoveState? MoveState { get; set; }
    /// <summary>How many times it came in sight without being spawned at that moment.</summary>
    public int TimesInRange { get; set; }
    /// <summary>How far from the player (along the ground) it was each time it came in sight so, with the map; only
    /// the times when the place of the player was known just then.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public List<FirstSight>? SeenFrom { get; set; }
    /// <summary>What the server tells of how far it can be seen, null = nothing special.</summary>
    public VisibilityDistance? ToldVisibility { get; set; }
    /// <summary>What its template gives a creature, as it was when it was created the first time.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public SniffCreatureLook? Look { get; set; }
    /// <summary>Of a creature with its own model, null = unknown.</summary>
    [System.Text.Json.Serialization.JsonIgnore]
    [Newtonsoft.Json.JsonIgnore]
    public ModelSize? ModelSize { get; set; }
    /// <summary>The first look of a creature which was alive, out of combat and already there. Null = never seen so.</summary>
    public SniffCreatureState? State { get; set; }
}

/// <param name="FromMs">in the time of the sniff</param>
/// <param name="ToMs">null = until the last packet of the creature</param>
public readonly record struct ControlledTime(long FromMs, long? ToMs)
{
    public bool Contains(long timeMs) => timeMs >= FromMs && !(timeMs >= ToMs);
}

/// <summary>Where a creature stands when it does not fight.</summary>
public readonly record struct SniffHome(float[] Position, float? Orientation);
