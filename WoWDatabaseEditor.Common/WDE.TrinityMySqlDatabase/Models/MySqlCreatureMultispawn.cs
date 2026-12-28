using LinqToDB.Mapping;

namespace WDE.TrinityMySqlDatabase.Models;

/// <summary>Another creature which can appear at a spawn (AzerothCore).</summary>
[Table(Name = "creature_multispawn")]
public class MySqlCreatureMultispawn
{
    [PrimaryKey]
    [Column(Name = "spawnId")]
    public uint SpawnId { get; set; }

    [PrimaryKey]
    [Column(Name = "entry")]
    public uint Entry { get; set; }
}
