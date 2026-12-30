using WDE.Common.Utils;

namespace WDE.Common.Database
{
    public interface ICreature
    {
        uint Guid { get; }
        uint Entry { get; }
        
        int Map { get; }
        uint? PhaseMask { get; }
        SmallReadOnlyList<int>? PhaseId { get; }
        int? PhaseGroup { get; }
        int EquipmentId { get; }
        uint Model { get; }
        MovementType MovementType { get; }
        float WanderDistance { get; }
        
        float X { get; }
        float Y { get; }
        float Z { get; }
        float O { get; }
        
        uint SpawnKey => 0;

        RespawnTime Respawn => default;

        /// <summary>The difficulties of the map as bits, null = the core has none or <see cref="Difficulties"/>.</summary>
        uint? SpawnMask => null;

        /// <summary>The difficulties of the map as a list, null = the core has <see cref="SpawnMask"/>.</summary>
        string? Difficulties => null;
    }

    public enum MovementType
    {
        Idle = 0,
        Random = 1,
        Waypoint = 2,
        /// <summary>The whole path is one closed spline (CMaNGOS, TrinityCore Cataclysm).</summary>
        SplinePath = 3,
        LinearPath = 4 // cmangos
    }

    public static class MovementTypeExtensions
    {
        public static bool HasPath(this MovementType movement) => movement is MovementType.Waypoint or MovementType.SplinePath or MovementType.LinearPath;
    }

    public interface IBaseCreatureAddon
    {
        uint PathId { get; }
        /// <summary>The path of <see cref="MovementType.SplinePath"/>, for cores which have it here.</summary>
        uint SplinePathId => 0;
        uint Mount { get; }
        uint MountCreatureId { get; }
        byte StandState { get; }
        byte VisFlags { get; }
        byte AnimTier { get; }
        byte Sheath { get; }
        byte PvP { get; }
        uint Emote { get; }
        /// <summary>What it plays all the time (AnimKit), for cores which have it.</summary>
        uint AiAnimKit => 0;
        uint VisibilityDistanceType { get; }
        string? Auras { get; }
    }

    public interface ICreatureAddon : IBaseCreatureAddon
    {
        uint Guid { get; }
    }

    public interface ICreatureTemplateAddon : IBaseCreatureAddon
    {
        uint Entry { get; }
    }

    public static class CreatureExtensions
    {
        public static SpawnKey Key(this ICreature that)
        {
            return new SpawnKey(that.Entry, that.Guid);
        }
    }
}