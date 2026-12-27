using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>An actor got on a vehicle.</summary>
/// <param name="Entry">of the rider</param>
/// <param name="TimeMs">from the start of the scene</param>
/// <param name="Packet">which tells it</param>
public readonly record struct ActorRide(uint Entry, long TimeMs, int Packet);

/// <summary>A line in a language which the player does not understand.</summary>
public readonly record struct UnclearLine(uint Entry, long TimeMs, int Packet);

/// <summary>An aura which an actor got in the moment of its spawn: nobody saw the creature yet, so the sniff has no cast.</summary>
/// <param name="Entry">of the actor</param>
/// <param name="Spell">of the aura</param>
/// <param name="TimeMs">from the start of the scene</param>
/// <param name="Packet">which tells it</param>
public readonly record struct SpawnAura(uint Entry, uint Spell, long TimeMs, int Packet);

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
    /// <summary>When each guid was seen first, and if it had just spawned.</summary>
    private readonly Dictionary<string, (long TimeMs, bool Spawned)> appeared = new();
    /// <summary>The last thing each guid did.</summary>
    private readonly Dictionary<string, long> lastSeen = new();
    /// <summary>When they got on a vehicle.</summary>
    private readonly List<ActorRide> rides = new();
    private readonly List<UnclearLine> unclearLines = new();
    private readonly List<SpawnAura> spawnAuras = new();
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
        // a rider is where its vehicle is, its own place is the one on it. null = nobody knows on what it rides
        var vehicleOf = new Dictionary<string, string?>();
        foreach (var guid in guids)
            if (ways.TryAdd(guid, []))
            {
                actors.Add(new Actor(objects[guid].Entry, ways[guid]));
                if (objects[guid].IsPassenger)
                    vehicleOf[guid] = objects[guid].RidesOn is { } vehicle ? vehicle.ToHexString() : null;
            }
        foreach (var e in events)
        {
            if (e.Guid is not { } moved)
                continue;
            if (ways.ContainsKey(moved) && e.Type is not (SniffEventType.Despawn or SniffEventType.OutOfRange))
                lastSeen[moved] = e.TimeMs;
            if (ways.ContainsKey(moved))
                switch (e.Type)
                {
                    case SniffEventType.Death when e.TimeMs >= start:
                        deaths.TryAdd(moved, e.TimeMs);
                        break;
                    case SniffEventType.VehicleEnter:
                        vehicleOf[moved] = e.Target;
                        if (e.TimeMs >= start)
                            rides.Add(new ActorRide(objects[moved].Entry, e.TimeMs - start, e.Packet));
                        break;
                    case SniffEventType.Chat when e.UnclearText != null && e.TimeMs >= start:
                        unclearLines.Add(new UnclearLine(objects[moved].Entry, e.TimeMs - start, e.Packet));
                        break;
                    case SniffEventType.AuraApplied when e.Spell is { } aura && appeared.TryGetValue(moved, out var came) && came.Spawned && e.TimeMs - came.TimeMs <= SceneBuilder.SameMomentMs:
                        spawnAuras.Add(new SpawnAura(objects[moved].Entry, aura, e.TimeMs - start, e.Packet));
                        break;
                    case SniffEventType.VehicleExit:
                        vehicleOf.Remove(moved);
                        break;
                    case SniffEventType.Spawn or SniffEventType.InRange:
                        appeared.TryAdd(moved, (e.TimeMs, e.Type == SniffEventType.Spawn));
                        break;
                }
            if (WayOf(e) is not { } way)
                continue;
            if (ways.TryGetValue(moved, out var own) && !vehicleOf.ContainsKey(moved))
                own.Add(way);
            foreach (var (rider, vehicle) in vehicleOf)
                if (vehicle == moved)
                    ways[rider].Add(way);
        }
    }

    /// <summary>When the only one of the entry did something the last time, also after the scene.</summary>
    /// <returns>null = there are several, or none</returns>
    public long? LastSeenOf(uint entry) => guidsOf[entry].Take(2).ToList() is [var only] && lastSeen.TryGetValue(only, out var last) ? last - start : null;

    /// <summary>When the ones of the entry got on a vehicle.</summary>
    public IEnumerable<ActorRide> RidesOf(uint entry) => rides.Where(r => r.Entry == entry);

    public IEnumerable<SpawnAura> SpawnAurasOf(uint entry) => spawnAuras.Where(a => a.Entry == entry);

    public IEnumerable<UnclearLine> UnclearLinesOf(uint entry) => unclearLines.Where(l => l.Entry == entry);

    /// <returns>null = it does not tell a place</returns>
    private static Way? WayOf(SniffEvent e) => ScenePosition.Of(e.Position) is not { } to ? null : e.Type switch
    {
        SniffEventType.Spawn or SniffEventType.InRange => new Way(e.TimeMs, e.TimeMs, [to]),
        SniffEventType.Move or SniffEventType.MoveRandom or SniffEventType.Jump => new Way(e.TimeMs, e.TimeMs + (e.DurationMs ?? 0), PlacesOf(e, to)),
        _ => null
    };

    /// <returns>when the first actor of the entry spawns in the scene, null = one was there before, or nobody knows</returns>
    public long? SpawnOf(uint entry)
    {
        long? first = null;
        foreach (var guid in guidsOf[entry])
            if (!appeared.TryGetValue(guid, out var seen) || !seen.Spawned || seen.TimeMs < start)
                return null;
            else if (!(first < seen.TimeMs - start))
                first = seen.TimeMs - start;
        return first;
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
