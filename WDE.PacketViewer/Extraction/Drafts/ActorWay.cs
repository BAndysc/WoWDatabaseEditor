using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Where an actor is after one event.</summary>
/// <param name="TimeMs">when it leaves</param>
/// <param name="ArrivesMs">when it is at the last place</param>
/// <param name="Places">one place = it is just there</param>
internal readonly record struct ActorWay(long TimeMs, long ArrivesMs, IReadOnlyList<ScenePosition> Places)
{
    public static bool IsWay(SniffEvent e) => e.Position != null && e.Type is SniffEventType.Spawn or SniffEventType.InRange or SniffEventType.Move or SniffEventType.MoveRandom or SniffEventType.Jump or SniffEventType.Teleported;

    /// <returns>null = the event does not tell a place</returns>
    public static ActorWay? Of(SniffEvent e) => !IsWay(e) || ScenePosition.Of(e.Position) is not { } to ? null
        : e.Type is SniffEventType.Spawn or SniffEventType.InRange or SniffEventType.Teleported ? new ActorWay(e.TimeMs, e.TimeMs, [to])
        : new ActorWay(e.TimeMs, e.TimeMs + (e.DurationMs ?? 0), PlacesOf(e, to));

    /// <summary>Where somebody is who is no actor of a scene.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="guid">of anything</param>
    /// <param name="timeMs">of the sniff</param>
    /// <returns>null = it was not seen yet</returns>
    public static ScenePosition? PlaceOf(IReadOnlyList<SniffEvent> events, string guid, long timeMs)
    {
        for (int i = events.FirstAt(timeMs + 1) - 1; i >= 0; --i)
            if (events[i].Guid == guid && Of(events[i]) is { } way)
                return way.PlaceAt(timeMs);
        return null;
    }

    /// <summary>To the closest one of others, who are no actors of a scene.</summary>
    /// <param name="events">of the sniff by the guid</param>
    /// <param name="actor">who looks for them</param>
    /// <param name="others">their guids</param>
    /// <param name="timeMs">of the sniff</param>
    /// <returns>null = where they are is not known</returns>
    public static float? DistanceToClosest(ILookup<string, SniffEvent> events, string actor, IEnumerable<string> others, long timeMs)
    {
        if (LastPlaceOf(actor) is not { } from)
            return null;
        float? closest = null;
        foreach (var other in others)
            if (other != actor && LastPlaceOf(other) is { } to && from.DistanceTo(to) is var distance && !(distance >= closest))
                closest = distance;
        return closest;

        ScenePosition? LastPlaceOf(string guid)
        {
            ActorWay? last = null;
            foreach (var e in events[guid])
                if (e.TimeMs > timeMs)
                    break;
                else if (Of(e) is { } way)
                    last = way;
            return last?.PlaceAt(timeMs);
        }
    }

    public ScenePosition PlaceAt(long timeMs)
    {
        var left = ArrivesMs <= TimeMs ? 1 : Math.Min(1, (float)(timeMs - TimeMs) / (ArrivesMs - TimeMs));
        var length = 0f;
        for (int i = 1; i < Places.Count; ++i)
            length += Places[i - 1].DistanceTo(Places[i]);
        length *= left;
        for (int i = 1; i < Places.Count; ++i)
        {
            var part = Places[i - 1].DistanceTo(Places[i]);
            if (part > 0 && length <= part)
                return Places[i - 1].Towards(Places[i], length / part);
            length -= part;
        }
        return Places[^1];
    }

    private static List<ScenePosition> PlacesOf(SniffEvent move, ScenePosition to)
    {
        var places = new List<ScenePosition>();
        if (ScenePosition.Of(move.From) is { } from)
            places.Add(from);
        foreach (var point in move.Points ?? [])
            if (ScenePosition.Of(point) is { } place)
                places.Add(place);
        if (places.Count == 0 || places[^1] != to)
            places.Add(to);
        return places;
    }
}
