using WDE.Common.Database;
using WDE.Common.Utils;

namespace WDE.QueryGenerators.Models;

public struct GameObjectSpawnModelEssentials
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
    /// <summary>The same as the rotation, for objects which only stand on the ground</summary>
    public float O { get; set; }
    public float Rotation0 { get; set; }
    public float Rotation1 { get; set; }
    public float Rotation2 { get; set; }
    public float Rotation3 { get; set; }
    public uint State { get; set; }
    public byte AnimProgress { get; set; }
    /// <summary>null = <see cref="DefaultRespawn"/></summary>
    public RespawnTime? Respawn { get; set; }
    /// <summary>The difficulties as a list, for cores without a mask. null = no difficulty, as outside of dungeons</summary>
    public string? Difficulties { get; set; }

    /// <summary>The default of the tables is 0: an object which was used would never come back.</summary>
    public static readonly RespawnTime DefaultRespawn = new(120);
    public string? __comment { get; set; } // Optional comment field for additional information
}