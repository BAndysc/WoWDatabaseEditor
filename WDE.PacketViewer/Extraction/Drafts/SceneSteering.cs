using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The player steers an actor for some time, and then it goes its own way: a timer would take the player away in the middle of the task.</summary>
public static class SceneSteering
{
    /// <summary>One time when a player got on and steered.</summary>
    /// <param name="Vehicle">the guid</param>
    /// <param name="GotOn">the time in the sniff</param>
    /// <param name="Leaves">the first move which the player does not make</param>
    /// <param name="From">where it begins</param>
    private readonly record struct Ride(string Vehicle, long GotOn, SniffEvent Leaves, ScenePosition From)
    {
        public int AfterMs => (int)(Leaves.TimeMs - GotOn);
    }

    /// <summary>It is that far away from where the player got on, and no move brought it there: the player did.</summary>
    private const float SteeredYards = 15;
    /// <summary>Rides which end that far from each other on one axis end at the same border.</summary>
    private const float SameBorderYards = 15;
    /// <summary>With fewer rides the same coordinate can be by chance.</summary>
    private const int EnoughRides = 3;

    /// <param name="events">of the sniff</param>
    /// <param name="objects">all of the sniff by the guid</param>
    /// <param name="steps">of the scene</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    public static IEnumerable<string> NotesOf(IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects, IReadOnlyList<SceneStep> steps, long startMs)
    {
        foreach (var vehicle in steps.Where(s => s is { Kind: SceneStepKind.Move, Actor: not null }).DistinctBy(s => s.Actor))
        {
            var rides = RidesOf(vehicle.Entry, events, objects);
            var known = rides.FindIndex(r => r.Vehicle == vehicle.Actor && r.Leaves.Packet == vehicle.Packet);
            if (known == -1)
                continue;
            var ride = rides[known];
            yield return DraftQuestion.Of($"The player gets on {vehicle.Entry} at {ride.GotOn - startMs} ms and steers it, until it goes its own way at {ride.Leaves.TimeMs - startMs} ms (packet {ride.Leaves.Packet}): " +
                (rides.Count > 1 ? $"in the {rides.Count} rides of the sniff that is {TimeRange.Of(rides.ConvertAll(r => r.AfterMs))} after the player got on{DescribeBorder(rides)}. " : "") +
                "The draft has a timer there, which is wrong. The place, or what the player has done until then starts it: replace the timer by that event");
        }
    }

    private static List<Ride> RidesOf(uint entry, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        var rides = new List<Ride>();
        for (int i = 0; i < events.Count; ++i)
            if (events[i] is { Type: SniffEventType.VehicleEnter, ObjectType: UniversalHighGuid.Player, Target: { } vehicle } gotOn && objects.TryGetValue(vehicle, out var info) && info.Entry == entry
                && FindRide(vehicle, gotOn.TimeMs, ScenePosition.Of(info.FirstPosition), i, events) is { } ride
                // (in a seat without control the server moves it, also when the sniff lacks a part of the way)
                && info.Controlled.Exists(c => c.FromMs <= ride.Leaves.TimeMs && !(c.ToMs <= gotOn.TimeMs)))
                rides.Add(ride);
        return rides;
    }

    /// <returns>null = it goes only where the server sends it</returns>
    private static Ride? FindRide(string vehicle, long gotOn, ScenePosition? spawnedAt, int index, IReadOnlyList<SniffEvent> events)
    {
        var place = spawnedAt;
        for (int i = events.FirstAt(gotOn - SceneTrigger.MaxDelay); i < index; ++i)
            if (events[i].Type == SniffEventType.Move && events[i].Guid == vehicle)
                place = ScenePosition.Of(events[i].Position);
        for (int i = index + 1; i < events.Count; ++i)
        {
            var e = events[i];
            if (e.Type == SniffEventType.VehicleExit && e.ObjectType == UniversalHighGuid.Player && e.Target == vehicle || e.Type == SniffEventType.Despawn && e.Guid == vehicle)
                return null;
            if (e.Type == SniffEventType.Move && e.Guid == vehicle)
                return place is { } before && ScenePosition.Of(e.From) is { } from && before.DistanceTo(from) >= SteeredYards ? new Ride(vehicle, gotOn, e, from) : null;
        }
        return null;
    }

    /// <summary>All of them end at a line across the map.</summary>
    private static string DescribeBorder(List<Ride> rides)
    {
        if (rides.Count < EnoughRides)
            return "";
        foreach (var (axis, places) in new[] { ("x", rides.ConvertAll(r => r.From.X)), ("y", rides.ConvertAll(r => r.From.Y)) })
            if (places.Max() - places.Min() <= SameBorderYards)
                return $", always at {axis} = {places.Min():0} to {places.Max():0}, so maybe at a border";
        return "";
    }
}
