using LinqToDB.Mapping;
using WDE.Common.Database;

namespace WDE.CMMySqlDatabase.Models;

[Table(Name = "pool_creature_template")]
public class PoolCreatureTemplate : IPoolCreatureEntryMember
{
    [PrimaryKey]
    [Column(Name = "id")]
    public uint Entry { get; set; }

    [Column(Name = "pool_entry")]
    public uint PoolEntry { get; set; }

    [Column(Name = "chance")]
    public float Chance { get; set; }

    [Column(Name = "description")]
    public string? Description { get; set; }
}

[Table(Name = "pool_gameobject_template")]
public class PoolGameObjectTemplate : IPoolGameObjectEntryMember
{
    [PrimaryKey]
    [Column(Name = "id")]
    public uint Entry { get; set; }

    [Column(Name = "pool_entry")]
    public uint PoolEntry { get; set; }

    [Column(Name = "chance")]
    public float Chance { get; set; }

    [Column(Name = "description")]
    public string? Description { get; set; }
}
