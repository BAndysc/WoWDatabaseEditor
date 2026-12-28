namespace WDE.Common.Services.IdGenerator;

[IdTypeName("Creature guid")]
public sealed class CreatureGuidIdType : IIdType
{
    /// <summary>Entry of the creature being spawned; optional, some sources may use it.</summary>
    public uint Entry { get; init; }
}

[IdTypeName("Gameobject guid")]
public sealed class GameObjectGuidIdType : IIdType
{
    /// <summary>Entry of the gameobject being spawned; optional, some sources may use it.</summary>
    public uint Entry { get; init; }
}

[IdTypeName("Condition entry (mangos)")]
public sealed class MangosConditionEntryIdType : IIdType
{
    /// <summary>Highest condition_entry already used by the caller's unsaved document.</summary>
    public long LocalMax { get; init; }
}

/// <summary>A spawn_group of CMaNGOS. The waypoint_path of its formation gets the same id, so it is free there as well.</summary>
[IdTypeName("Spawn group (mangos)")]
public sealed class MangosSpawnGroupIdType : IIdType
{
    /// <summary>Where the spawns of the group are.</summary>
    public int Map { get; init; }
}

/// <summary>A pool of spawns (`pool_template`).</summary>
[IdTypeName("Spawn pool")]
public sealed class PoolIdType : IIdType;
