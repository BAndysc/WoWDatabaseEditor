using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A creature which carries an actor and sets off during the scene.</summary>
/// <param name="FirstMove">of the carrier</param>
/// <param name="Rider">the entry of an actor on it</param>
public readonly record struct SceneCarrier(SniffEvent FirstMove, uint Rider)
{
    /// <summary>What carries the actors, and is no actor: without its way they stay where they are.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="objects">all of the sniff by the guid</param>
    /// <param name="actors">the guids</param>
    /// <param name="fromPacket">the first packet</param>
    /// <param name="toPacket">the last packet</param>
    public static List<SceneCarrier> Find(IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects,
        IReadOnlySet<string> actors, int fromPacket, int toPacket)
    {
        var riders = new Dictionary<string, uint>();
        foreach (var actor in actors)
            // (a vehicle can ride on another one)
            for (var rider = actor; objects.GetValueOrDefault(rider)?.RidesOn is { } vehicle; rider = vehicle.ToHexString())
                if (!riders.TryAdd(vehicle.ToHexString(), objects[actor].Entry))
                    break;
        if (riders.Count == 0)
            return [];
        // (one which was on its way before does not set off because of the scene)
        return [.. events.TakeWhile(e => e.Packet <= toPacket).Where(e => e is { Type: SniffEventType.Move, Guid: not null } && riders.ContainsKey(e.Guid) && !actors.Contains(e.Guid))
            .DistinctBy(e => e.Guid).Where(e => e.Packet >= fromPacket).Select(e => new SceneCarrier(e, riders[e.Guid!]))];
    }
}
