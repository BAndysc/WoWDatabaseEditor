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
