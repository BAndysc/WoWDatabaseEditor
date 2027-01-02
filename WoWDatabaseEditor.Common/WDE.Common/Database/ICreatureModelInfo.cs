namespace WDE.Common.Database;

public interface ICreatureModelInfo
{
    public uint DisplayId { get; }
    public float BoundingRadius { get; }
    public float CombatReach { get; }
    /// <summary>false = the database has the radius and the reach somewhere else</summary>
    public bool IsSizeKnown => true;
    public uint Gender { get; }
}