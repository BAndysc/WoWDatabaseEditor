using System.Collections.Generic;
using System.Numerics;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Extraction.Verification;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction;

/// <summary>Creatures which belong to a gameobject, e.g. the invisible target on it: the server makes both together and gives them the same number.</summary>
internal sealed class AttachedCreatures
{
    private const float SamePlaceYards = 5;

    private readonly Dictionary<ulong, SniffObjectInfo> objects = new();

    /// <param name="seen">everything in the sniffs, also what nobody asked for</param>
    public AttachedCreatures(IEnumerable<(UniversalGuid Guid, SniffObjectInfo Info)> seen)
    {
        foreach (var (guid, info) in seen)
            if (guid is { Type: UniversalHighGuid.GameObject, KindCase: UniversalGuid.KindOneofCase.Guid128 })
                objects[guid.Guid128.Low] = info;
    }

    /// <returns>the gameobject, null = the creature is there alone, or the client is older than such numbers</returns>
    public SniffObjectInfo? ObjectOf(SniffedObject creature) =>
        !creature.IsGameObject && creature.Guid.KindCase == UniversalGuid.KindOneofCase.Guid128 && objects.GetValueOrDefault(creature.Guid.Guid128.Low) is { } item
        && ScenePosition.Of(item.FirstPosition) is { } at && creature.Position is { } position && Vector3.Distance(new Vector3(at.X, at.Y, at.Z), position) <= SamePlaceYards ? item : null;
}
