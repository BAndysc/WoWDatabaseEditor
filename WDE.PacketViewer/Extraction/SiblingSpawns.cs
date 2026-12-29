using WDE.PacketViewer.Extraction.Pools;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Utils;

namespace WDE.PacketViewer.Extraction;

/// <summary>What a sniff does not tell about a spawn, taken from the other spawns of the entry: what most of them have.</summary>
public readonly record struct SiblingSpawns(RespawnTime? Respawn, uint? SpawnMask, string? Difficulties, int? EquipmentId, float? WanderDistance, uint? PhaseMask, uint? PhaseId)
{
    /// <summary>`spawnMask` with the first difficulty only, also the one outside of dungeons.</summary>
    public const uint FirstDifficulty = 1;
    /// <summary>The first bit is the phase everybody is in on cores with masks.</summary>
    public const uint NormalPhaseMask = 1;

    public static SiblingSpawns Of(IReadOnlyList<ICreature> spawns, int map)
    {
        // the difficulties and the phases are those of the map
        var there = spawns.Where(s => s.Map == map).ToList();
        return new SiblingSpawns(UsualRespawn(spawns.Select(s => s.Respawn)), Usual(there.Select(s => s.SpawnMask)),
            Usual(there.Select(s => s.Difficulties)), Usual(spawns.Select(s => (int?)s.EquipmentId)), UsualWanderDistance(spawns),
            Usual(there.Select(s => s.PhaseMask)), Usual(there.Select(s => OnlyPhase(s.PhaseId))));
    }

    public static SiblingSpawns Of(IReadOnlyList<IGameObject> spawns, int map)
    {
        var there = spawns.Where(s => s.Map == map).ToList();
        return new SiblingSpawns(UsualRespawn(spawns.Select(s => s.Respawn)), Usual(there.Select(s => s.SpawnMask)),
            Usual(there.Select(s => s.Difficulties)), null, null,
            Usual(there.Select(s => s.PhaseMask)), Usual(there.Select(s => OnlyPhase(s.PhaseId))));
    }

    /// <summary>Nobody sees both: each has a spawn of its own, also when they stand on the same spot.</summary>
    /// <param name="otherMask">of the spawn on the spot</param>
    /// <param name="otherIds">of the spawn on the spot</param>
    public bool AreInOtherPhaseThan(uint? otherMask, SmallReadOnlyList<int>? otherIds) => PhaseMask is { } mask && otherMask is { } other
        ? (mask & other) == 0
        : PhaseId is { } phase && OnlyPhase(otherIds) is { } otherPhase && phase != otherPhase;

    private const int Nearest = 3;
    /// <summary>In yards: farther away is another place.</summary>
    private const float NearestRange = 300;

    /// <summary>An entry can be in one phase at a battle, and in another one everywhere else.</summary>
    /// <param name="spawns">of the entry, which the player could see</param>
    /// <param name="map">of the place</param>
    /// <param name="position">of the place</param>
    /// <returns>the phase of the closest ones, null = they have different ones, or there are too few</returns>
    public static uint? PhaseOfNearest(IEnumerable<PlacedSpawn> spawns, int map, Vector3 position)
    {
        var phases = spawns.Where(s => s.Map == map && Vector3.Distance(s.Position, position) <= NearestRange).OrderBy(s => Vector3.Distance(s.Position, position))
            .Take(Nearest).Select(s => OnlyPhase(s.Phases)).ToList();
        return phases.Count == Nearest && phases[0] is { } phase && phases.TrueForAll(p => p == phase) ? phase : null;
    }

    /// <summary>So many tell what is usual around the place.</summary>
    private const int Neighbours = 9;

    /// <summary>With the respawn time of the closest ones: elsewhere they can come back at another pace, e.g. in the pools of another zone.</summary>
    /// <param name="spawns">of the entry on the map of the place</param>
    /// <param name="position">of the place</param>
    public SiblingSpawns WithRespawnAround(IEnumerable<(RespawnTime Respawn, Vector3 Position)> spawns, Vector3 position) =>
        UsualRespawn(spawns.Where(s => s.Respawn.IsKnown).OrderBy(s => Vector3.DistanceSquared(s.Position, position)).Take(Neighbours).Select(s => s.Respawn)) is { } around ? this with { Respawn = around } : this;

    /// <returns>0 = none, null = several</returns>
    private static uint? OnlyPhase(SmallReadOnlyList<int>? phases) => phases is { Count: > 0 } some ? some.Count == 1 ? (uint)some[0] : null : 0;

    /// <summary>null = most of them don't wander.</summary>
    private static float? UsualWanderDistance(IReadOnlyList<ICreature> spawns)
    {
        var wandering = spawns.Where(s => s.MovementType == MovementType.Random && s.WanderDistance > 0).ToList();
        return wandering.Count * 2 > spawns.Count ? Usual(wandering.Select(s => (float?)s.WanderDistance)) : null;
    }

    private static RespawnTime? UsualRespawn(IEnumerable<RespawnTime> times) =>
        Usual(times.Where(t => t.IsKnown).Select(t => (RespawnTime?)t));

    private static T? Usual<T>(IEnumerable<T?> values) =>
        values.Where(v => v != null).GroupBy(v => v).OrderByDescending(g => g.Count()).Select(g => g.Key).FirstOrDefault();
}
