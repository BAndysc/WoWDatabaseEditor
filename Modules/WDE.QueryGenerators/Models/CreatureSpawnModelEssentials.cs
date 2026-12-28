using WDE.Common.Database;
using WDE.Common.Utils;

namespace WDE.QueryGenerators.Models;

public struct CreatureSpawnModelEssentials
{
    public uint Guid { get; set; }
    public uint Entry { get; set; }
    public int Map { get; set; }
    public uint SpawnMask { get; set; }
    public uint PhaseMask { get; set; }
    public SmallReadOnlyList<uint> PhaseId { get; set; }
    public float X { get; set; }
    public float Y { get; set; }
    public float Z { get; set; }
    public float O { get; set; }
    /// <summary>null = <see cref="DefaultRespawn"/></summary>
    public RespawnTime? Respawn { get; set; }
    /// <summary>The difficulties as a list, for cores without a mask. null = no difficulty, as outside of dungeons</summary>
    public string? Difficulties { get; set; }
    public MovementType MovementType { get; set; }
    /// <summary>In yards, for the random movement</summary>
    public float WanderDistance { get; set; }
    /// <summary>The row of creature_equip_template, 0 = holds nothing. For cores where it is not of the entry</summary>
    public int EquipmentId { get; set; }

    /// <summary>The default of the tables.</summary>
    public static readonly RespawnTime DefaultRespawn = new(120);
    public string? __comment { get; set; } // Optional comment field for additional information
}