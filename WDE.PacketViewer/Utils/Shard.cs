using System.Collections.Generic;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Utils;

/// <summary>Newer servers run several copies of the world, and move the player from one to another. The same spawn has another guid in each of them.</summary>
/// <param name="Realm">of the guid</param>
/// <param name="Server">of the guid</param>
public readonly record struct Shard(uint Realm, uint Server)
{
    private const int RealmShift = 42, ServerShift = 40;
    private const uint RealmMask = 0x1FFF, ServerMask = 0xFFFFFF;

    /// <returns>null = guids of old clients don't tell it</returns>
    public static Shard? Of(in UniversalGuid guid) => guid.KindCase != UniversalGuid.KindOneofCase.Guid128 ? null
        : new Shard((uint)(guid.Guid128.High >> RealmShift) & RealmMask, (uint)(guid.Guid128.Low >> ServerShift) & ServerMask);
}

/// <summary>Finds the packets in which the server moves the player to another copy of the world: all around it vanish at once, and their copies are there instead.</summary>
public sealed class ShardChangeFinder
{
    /// <summary>One alone can vanish on its own while a visitor of another copy comes.</summary>
    private const int LeastObjects = 2;

    private readonly List<Shard> gone = [], came = [];

    /// <returns>the shard which the player left, null = it stays where it is</returns>
    public Shard? LeftIn(ref readonly PacketUpdateObject packet)
    {
        if (packet.Destroyed.AsSpan().Length < LeastObjects || packet.Created.AsSpan().Length < LeastObjects)
            return null;
        gone.Clear();
        came.Clear();
        foreach (ref readonly var destroyed in packet.Destroyed.AsSpan())
            if (IsOfWorld(destroyed.Guid) && Shard.Of(destroyed.Guid) is { } shard)
                gone.Add(shard);
        foreach (ref readonly var created in packet.Created.AsSpan())
            if (created.CreateType == CreateObjectType.InRange && IsOfWorld(created.Guid) && Shard.Of(created.Guid) is { } shard)
                came.Add(shard);
        return Left(gone, came);
    }

    /// <param name="gone">the shards of the ones which vanished</param>
    /// <param name="came">of the ones which came into sight</param>
    internal static Shard? Left(IReadOnlyList<Shard> gone, IReadOnlyList<Shard> came)
    {
        if (gone.Count < LeastObjects || came.Count < LeastObjects)
            return null;
        foreach (var shard in gone)
            if (shard != gone[0])
                return null;
        foreach (var shard in came)
            if (shard == gone[0])
                return null;
        return gone[0];
    }

    private static bool IsOfWorld(in UniversalGuid guid) => guid.Type is UniversalHighGuid.Creature or UniversalHighGuid.Vehicle or UniversalHighGuid.GameObject;
}
