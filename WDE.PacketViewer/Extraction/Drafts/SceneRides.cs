using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Finds the vehicles which disappear because the player who summoned them gets out.</summary>
public static class SceneRides
{
    /// <summary>The vehicle is gone that soon.</summary>
    private const int GoneMs = 1000;

    public static string Describe(SceneStep despawn) =>
        $"{despawn.Entry} disappears at {despawn.Time} ms because the player who summoned it gets out: the core does it on its own, it is not in the draft";

    /// <summary>Tells the despawns about it.</summary>
    /// <param name="steps">of the scene</param>
    /// <param name="events">of the sniff</param>
    /// <param name="objects">all of the sniff by the guid</param>
    public static void Mark(IReadOnlyList<SceneStep> steps, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        foreach (var step in steps)
            step.IsLeftByRider = step is { Kind: SceneStepKind.Despawn, Actor: { } vehicle } && objects.GetValueOrDefault(vehicle) is { SummonedByPlayer: true, SummonedBy: { } owner } &&
                                 GetsOut(owner, vehicle, step.Packet, events);
    }

    /// <summary>The last thing that the player did with a vehicle before the packet is to leave this one.</summary>
    private static bool GetsOut(string player, string vehicle, int packet, IReadOnlyList<SniffEvent> events)
    {
        SniffEvent? exit = null;
        string? ridesOn = null;
        foreach (var e in events)
        {
            if (e.Packet > packet)
                break;
            if (e.Guid == player && e.Type == SniffEventType.VehicleEnter)
                (ridesOn, exit) = (e.Target, null);
            else if (e.Guid == player && e.Type == SniffEventType.VehicleExit)
                exit = e;
            else if (e.Packet == packet && e.Guid == vehicle)
                return ridesOn == vehicle && e.TimeMs - exit?.TimeMs <= GoneMs;
        }
        return false;
    }
}
