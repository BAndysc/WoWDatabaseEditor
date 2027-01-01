using WDE.Common.Database;

namespace WDE.QueryGenerators.Models;

/// <summary>Columns of creature_template to change, null = is left as it is.</summary>
public struct CreatureTemplateUpdate
{
    public uint Entry { get; init; }
    public uint? Faction { get; init; }
    /// <summary>Flags to add, those it has are kept</summary>
    public uint? AddNpcFlags { get; init; }
    /// <summary>Flags to add, those it has are kept</summary>
    public GameDefines.UnitFlags? AddUnitFlags { get; init; }
    /// <summary>Flags to take away, the others are kept</summary>
    public GameDefines.UnitFlags? RemoveUnitFlags { get; init; }
    public float? SpeedWalk { get; init; }
    public float? SpeedRun { get; init; }
    /// <summary>The seats which it has as a vehicle.</summary>
    public uint? VehicleId { get; init; }
    /// <summary>Its death counts for quests as one of this creature, too.</summary>
    public uint? KillCredit1 { get; init; }
    /// <summary>As the first one</summary>
    public uint? KillCredit2 { get; init; }
    public string? Comment { get; init; }

    /// <summary>It changes nothing.</summary>
    public bool IsEmpty => this is { Faction: null, AddNpcFlags: null, AddUnitFlags: null, RemoveUnitFlags: null, SpeedWalk: null, SpeedRun: null, VehicleId: null, KillCredit1: null, KillCredit2: null };
}
