using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Utils;

namespace WDE.Common.Database;

/// <summary>A spawn on which one of several creatures or objects appears, and one of them. There is a choice for each.</summary>
/// <param name="Spawn">its own entry can be 0</param>
/// <param name="Entry">which can appear there</param>
public readonly record struct SpawnChoice<T>(T Spawn, uint Entry);

/// <summary>A spawn while the given one of its creatures is there.</summary>
public sealed class ChosenCreature(ICreature spawn, uint entry) : ICreature
{
    /// <summary>As it is in the database.</summary>
    public ICreature Spawn => spawn;
    public uint Entry => entry;
    public uint Guid => spawn.Guid;
    public int Map => spawn.Map;
    public uint? PhaseMask => spawn.PhaseMask;
    public SmallReadOnlyList<int>? PhaseId => spawn.PhaseId;
    public int? PhaseGroup => spawn.PhaseGroup;
    public int EquipmentId => spawn.EquipmentId;
    public uint Model => spawn.Model;
    public MovementType MovementType => spawn.MovementType;
    public float WanderDistance => spawn.WanderDistance;
    public float X => spawn.X;
    public float Y => spawn.Y;
    public float Z => spawn.Z;
    public float O => spawn.O;
    public uint SpawnKey => spawn.SpawnKey;
    public RespawnTime Respawn => spawn.Respawn;
    public uint? SpawnMask => spawn.SpawnMask;
    public string? Difficulties => spawn.Difficulties;
}

/// <summary>A spawn while the given one of its objects is there.</summary>
public sealed class ChosenGameObject(IGameObject spawn, uint entry) : IGameObject
{
    /// <summary>As it is in the database.</summary>
    public IGameObject Spawn => spawn;
    public uint Entry => entry;
    public uint Guid => spawn.Guid;
    public int Map => spawn.Map;
    public uint? PhaseMask => spawn.PhaseMask;
    public SmallReadOnlyList<int>? PhaseId => spawn.PhaseId;
    public int? PhaseGroup => spawn.PhaseGroup;
    public float X => spawn.X;
    public float Y => spawn.Y;
    public float Z => spawn.Z;
    public float Orientation => spawn.Orientation;
    public float Rotation0 => spawn.Rotation0;
    public float Rotation1 => spawn.Rotation1;
    public float Rotation2 => spawn.Rotation2;
    public float Rotation3 => spawn.Rotation3;
    public float ParentRotation0 => spawn.ParentRotation0;
    public float ParentRotation1 => spawn.ParentRotation1;
    public float ParentRotation2 => spawn.ParentRotation2;
    public float ParentRotation3 => spawn.ParentRotation3;
    public uint SpawnKey => spawn.SpawnKey;
    public RespawnTime Respawn => spawn.Respawn;
    public uint? SpawnMask => spawn.SpawnMask;
    public string? Difficulties => spawn.Difficulties;
    public int SpawnTimeSecs => spawn.SpawnTimeSecs;
}

public static class SpawnChoiceExtensions
{
    /// <summary>All spawns where the creature can appear, also the ones which choose one of several.</summary>
    public static async Task<IReadOnlyList<ICreature>> GetSpawnsOfCreatureAsync(this IDatabaseProvider database, uint entry)
    {
        var fixedOnes = await database.GetCreaturesByEntryAsync(entry);
        var choices = (await database.GetCreatureSpawnChoicesAsync()).Where(c => c.Entry == entry).ToList();
        return WithChoices(entry, fixedOnes, choices);
    }

    /// <param name="entry">of the creature</param>
    /// <param name="spawns">with this entry</param>
    /// <param name="choices">of this entry</param>
    public static IReadOnlyList<ICreature> WithChoices(uint entry, IReadOnlyList<ICreature> spawns, IReadOnlyList<SpawnChoice<ICreature>> choices)
    {
        if (choices.Count == 0)
            return spawns;
        var chosen = choices.Select(c => c.Spawn.Guid).ToHashSet();
        return [.. spawns.Where(s => !chosen.Contains(s.Guid)), .. choices.Select(c => new ChosenCreature(c.Spawn, entry))];
    }

    /// <param name="entry">of the object</param>
    /// <param name="spawns">with this entry</param>
    /// <param name="choices">of this entry</param>
    public static IReadOnlyList<IGameObject> WithChoices(uint entry, IReadOnlyList<IGameObject> spawns, IReadOnlyList<SpawnChoice<IGameObject>> choices)
    {
        if (choices.Count == 0)
            return spawns;
        var chosen = choices.Select(c => c.Spawn.Guid).ToHashSet();
        return [.. spawns.Where(s => !chosen.Contains(s.Guid)), .. choices.Select(c => new ChosenGameObject(c.Spawn, entry))];
    }
}
