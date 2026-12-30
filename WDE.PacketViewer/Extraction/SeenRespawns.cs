using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction;

/// <summary>Something died, or was used up, and another one appeared at its place.</summary>
/// <param name="Seconds">in between</param>
/// <param name="Packet">of the appearance</param>
/// <param name="Unit">guid of the one which appeared</param>
public readonly record struct SeenRespawn(float Seconds, int Packet, string Unit);

/// <summary>How soon the spawns of an entry come back on a map.</summary>
/// <param name="Time">rounded</param>
/// <param name="Sooner">how many of <paramref name="All"/> were there much sooner</param>
/// <param name="Fitting">how many of them tell the time</param>
/// <param name="All">the soonest first</param>
public sealed record SeenRespawnTime(RespawnTime Time, int Sooner, int Fitting, IReadOnlyList<SeenRespawn> All)
{
    public int Later => All.Count - Sooner - Fitting;

    /// <summary>Servers add up to a half, so that not all come back at once.</summary>
    private const float MostLater = 1.5f;
    /// <summary>The server looks for what has to come back only now and then, and the packet takes its time.</summary>
    private const float LatencySeconds = 2;

    /// <param name="all">of the entry on the map</param>
    /// <returns>null = they don't agree</returns>
    public static SeenRespawnTime? Of(IEnumerable<SeenRespawn> all)
    {
        List<SeenRespawn> sorted = [.. all.OrderBy(r => r.Seconds)];
        // (one alone which is there sooner than the others came for another reason)
        for (int i = 0; i < sorted.Count; ++i)
            if (sorted.Skip(i).Count(r => r.Seconds <= sorted[i].Seconds * MostLater) is var fitting && fitting * 2 > sorted.Count)
                return new SeenRespawnTime(new RespawnTime(Round(sorted[i].Seconds)), i, fitting, sorted);
        return null;
    }

    /// <summary>Never longer than it was seen.</summary>
    private static int Round(float seconds)
    {
        var step = seconds switch { < 10 => 1, < 60 => 5, < 600 => 10, _ => 60 };
        return Math.Max(1, (int)((seconds < 10 ? seconds : seconds + LatencySeconds) / step) * step);
    }
}

/// <summary>Finds the spawns which came back while the player was there. The server tells it when something is new: what only comes into sight again doesn't count.</summary>
public sealed class SeenRespawns
{
    /// <summary>In yards.</summary>
    private const float SamePlace = 3;

    private readonly record struct Place(bool IsGameObject, uint Entry, int Map);

    private readonly Dictionary<Place, List<SeenRespawn>> found = new();

    /// <param name="sniffs">the events of each</param>
    /// <param name="all">creatures and gameobjects of them</param>
    public SeenRespawns(IReadOnlyList<IReadOnlyList<SniffEvent>> sniffs, IReadOnlyCollection<SniffedObject> all)
    {
        for (int sniff = 0; sniff < sniffs.Count; ++sniff)
        {
            var units = all.Where(u => !u.IsSummon && u.Sightings.Exists(s => s.Sniff == sniff)).ToDictionary(u => u.GuidString);
            var gone = new Dictionary<Place, List<(SniffedObject Unit, long TimeMs)>>();
            foreach (var e in sniffs[sniff])
            {
                if (e.Type is not (SniffEventType.Death or SniffEventType.Despawn or SniffEventType.Spawn) || e.Guid == null || !units.TryGetValue(e.Guid, out var unit))
                    continue;
                var place = new Place(unit.IsGameObject, unit.Entry, unit.Map);
                if (e.Type == SniffEventType.Spawn)
                    AddRespawn(place, unit, e, gone.GetValueOrDefault(place));
                // (a creature which only vanishes was sent away by a script)
                else if (unit.IsGameObject == (e.Type == SniffEventType.Despawn))
                    AddTo(gone, place, (unit, e.TimeMs));
            }
        }
    }

    /// <returns>null = nobody saw it, or the times don't agree</returns>
    public SeenRespawnTime? Of(bool isGameObject, uint entry, int map) => found.TryGetValue(new Place(isGameObject, entry, map), out var all) ? SeenRespawnTime.Of(all) : null;

    /// <summary>All entries with the map.</summary>
    public IEnumerable<(bool IsGameObject, uint Entry, int Map, SeenRespawnTime Time)> All =>
        found.Select(f => (f.Key, Time: SeenRespawnTime.Of(f.Value))).Where(f => f.Time != null).Select(f => (f.Key.IsGameObject, f.Key.Entry, f.Key.Map, f.Time!));

    private void AddRespawn(Place place, SniffedObject unit, SniffEvent spawn, List<(SniffedObject Unit, long TimeMs)>? gone)
    {
        if (gone == null || (spawn.Position is [var x, var y, var z, ..] ? new Vector3(x, y, z) : unit.Position) is not { } position)
            return;
        // (the last one of the place: a corpse can lie there for long)
        var index = gone.FindLastIndex(g => PlacesOf(g.Unit).Any(p => Vector3.Distance(p, position) <= SamePlace));
        if (index < 0)
            return;
        AddTo(found, place, new SeenRespawn((spawn.TimeMs - gone[index].TimeMs) / 1000f, spawn.Packet, unit.GuidString));
        gone.RemoveAt(index);
    }

    private static void AddTo<T>(Dictionary<Place, List<T>> lists, Place place, T item)
    {
        if (!lists.TryGetValue(place, out var list))
            lists[place] = list = [];
        list.Add(item);
    }

    /// <summary>Where it was seen first can be on its way.</summary>
    private static IEnumerable<Vector3> PlacesOf(SniffedObject unit)
    {
        if (unit.Position is { } seen)
            yield return seen;
        if (unit.DatabaseCreature is { } spawn)
            yield return new Vector3(spawn.X, spawn.Y, spawn.Z);
    }
}
