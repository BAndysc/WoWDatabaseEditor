using WDE.Common.Utils;

namespace WDE.Common.Database
{
    public interface IGameObject
    {
        uint Guid { get; }
        uint Entry { get; }

        public int Map { get; }
        public uint? PhaseMask { get; }
        SmallReadOnlyList<int>? PhaseId { get; }
        int? PhaseGroup { get; }
        public float X { get; }
        public float Y { get; }
        public float Z { get; }
        public float Orientation { get; }
        public float Rotation0 { get; }
        public float Rotation1 { get; }
        public float Rotation2 { get; }
        public float Rotation3 { get; }
        public float ParentRotation0 { get; }
        public float ParentRotation1 { get; }
        public float ParentRotation2 { get; }
        public float ParentRotation3 { get; }

        uint SpawnKey => 0;

        /// <summary>In seconds, negative: see <see cref="WaitsForScript"/>. 0 when the provider doesn't tell it.</summary>
        int SpawnTimeSecs => 0;

        RespawnTime Respawn => new(SpawnTimeSecs);

        /// <summary>The difficulties of the map as bits, null = the core has none or <see cref="Difficulties"/>.</summary>
        uint? SpawnMask => null;

        /// <summary>The difficulties of the map as a list, null = the core has <see cref="SpawnMask"/>.</summary>
        string? Difficulties => null;

        /// <summary>The server doesn't spawn it on its own: it is there only after a script respawned it.</summary>
        bool WaitsForScript => SpawnTimeSecs < 0;
    }

    public static class GameObjectExtensions
    {
        public static SpawnKey Key(this IGameObject that)
        {
            return new SpawnKey(that.Entry, that.Guid);
        }
    }
}