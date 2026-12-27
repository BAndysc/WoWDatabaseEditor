using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Where the actors of a scene are, at any moment of it.</summary>
public sealed class ActorPlaces
{
    /// <param name="TimeMs">when it leaves</param>
    /// <param name="ArrivesMs">when it is at the last place</param>
    /// <param name="Places">one place = it is just there</param>
    private readonly record struct Way(long TimeMs, long ArrivesMs, IReadOnlyList<ScenePosition> Places);

    private readonly record struct Actor(uint Entry, List<Way> Ways);

    private readonly List<Actor> actors = new();
    /// <summary>Of each guid.</summary>
    private readonly Dictionary<string, long> deaths = new();
    private readonly ILookup<uint, string> guidsOf;
    private readonly long start;

    /// <param name="events">of the whole sniff</param>
    /// <param name="guids">of the actors</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="start">when the scene begins in the sniff</param>
    public ActorPlaces(IReadOnlyList<SniffEvent> events, IReadOnlyList<string> guids, IReadOnlyDictionary<string, SniffObjectInfo> objects, long start)
    {
        this.start = start;
        guidsOf = guids.Distinct().ToLookup(guid => objects[guid].Entry);
        var ways = new Dictionary<string, List<Way>>();
        foreach (var guid in guids)
            // (the place of a passenger is the one on its vehicle)
            if (!objects[guid].IsPassenger && ways.TryAdd(guid, []))
                actors.Add(new Actor(objects[guid].Entry, ways[guid]));
        foreach (var e in events)
            if (e is { Type: SniffEventType.Death, Guid: { } dead } && e.TimeMs >= start && ways.ContainsKey(dead))
                deaths.TryAdd(dead, e.TimeMs);
            else if (e.Guid != null && ScenePosition.Of(e.Position) is { } to && ways.TryGetValue(e.Guid, out var ofActor))
                switch (e.Type)
                {
                    case SniffEventType.Spawn or SniffEventType.InRange:
                        ofActor.Add(new Way(e.TimeMs, e.TimeMs, [to]));
                        break;
                    case SniffEventType.Move or SniffEventType.MoveRandom or SniffEventType.Jump:
                        ofActor.Add(new Way(e.TimeMs, e.TimeMs + (e.DurationMs ?? 0), PlacesOf(e, to)));
                        break;
                }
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

    /// <returns>when all actors of the entry are dead, null = some of them live on</returns>
    public long? DeathOf(uint entry)
    {
        long? last = null;
        foreach (var guid in guidsOf[entry])
            if (!deaths.TryGetValue(guid, out var death))
                return null;
            else if (!(last > death - start))
                last = death - start;
        return last;
    }

    /// <summary>Between the closest creatures of the two entries.</summary>
    /// <param name="a">an entry</param>
    /// <param name="b">another one, or the same: then between two of its creatures</param>
    /// <param name="time">in the scene</param>
    /// <returns>null = where they are is not known</returns>
    public float? DistanceOf(uint a, uint b, long time)
    {
        float? closest = null;
        for (int i = 0; i < actors.Count; ++i)
            for (int j = 0; j < actors.Count; ++j)
                if (i != j && actors[i].Entry == a && actors[j].Entry == b && PlaceOf(actors[i], time) is { } from && PlaceOf(actors[j], time) is { } to &&
                    from.DistanceTo(to) is var distance && !(distance >= closest))
                    closest = distance;
        return closest;
    }

    /// <summary>Of the two moments: a script looks for an actor at the start, or when the actor has to do something.</summary>
    public float? FarthestOf(uint a, uint b, long start, long time) => (DistanceOf(a, b, start), DistanceOf(a, b, time)) switch
    {
        ({ } first, { } then) => Math.Max(first, then),
        var (first, then) => first ?? then
    };

    private ScenePosition? PlaceOf(Actor actor, long time)
    {
        var at = start + time;
        Way? last = null;
        foreach (var way in actor.Ways)
            if (way.TimeMs <= at)
                last = way;
            else
                break;
        if (last is not { } current)
            return null;
        var left = current.ArrivesMs <= current.TimeMs ? 1 : Math.Min(1, (float)(at - current.TimeMs) / (current.ArrivesMs - current.TimeMs));
        var length = 0f;
        for (int i = 1; i < current.Places.Count; ++i)
            length += current.Places[i - 1].DistanceTo(current.Places[i]);
        length *= left;
        for (int i = 1; i < current.Places.Count; ++i)
        {
            var part = current.Places[i - 1].DistanceTo(current.Places[i]);
            if (part > 0 && length <= part)
                return current.Places[i - 1].Towards(current.Places[i], length / part);
            length -= part;
        }
        return current.Places[^1];
    }
}
