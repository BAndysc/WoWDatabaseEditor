using LinqToDB.Mapping;

namespace WDE.CMMySqlDatabase.Models;

/// <summary>One of the creatures which can appear at a spawn, by chance.</summary>
[Table(Name = "creature_spawn_entry")]
public class CreatureSpawnEntry
{
    [PrimaryKey]
    [Column(Name = "guid")]
    public uint Guid { get; set; }

    [PrimaryKey]
    [Column(Name = "entry")]
    public uint Entry { get; set; }
}

/// <summary>One of the objects which can appear at a spawn, by chance.</summary>
[Table(Name = "gameobject_spawn_entry")]
public class GameObjectSpawnEntry
{
    [PrimaryKey]
    [Column(Name = "guid")]
    public uint Guid { get; set; }

    [PrimaryKey]
    [Column(Name = "entry")]
    public uint Entry { get; set; }
}

/// <summary>A creature for the players of each side, e.g. in a dungeon.</summary>
[Table(Name = "creature_conditional_spawn")]
public class CreatureConditionalSpawn
{
    [PrimaryKey]
    [Column(Name = "Guid")]
    public uint Guid { get; set; }

    [Column(Name = "EntryAlliance")]
    public uint EntryAlliance { get; set; }

    [Column(Name = "EntryHorde")]
    public uint EntryHorde { get; set; }
}
