using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction;

/// <summary>Many creatures of one entry stand close together, die and come back at other points all the time. Which one is which spawn can't be told then,
/// but their number can: when the database has as many as were ever there at once, none is missing.</summary>
public sealed class CrowdedPlaces
{
    /// <summary>So close to each other all of them are in sight, when they are there.</summary>
    private const float AroundYards = 30;
    /// <summary>Fewer spawns are no crowd: there each one can be told from the others.</summary>
    private const int LeastSpawns = 4;

    /// <summary>One creature of the entry, while it was alive and in sight.</summary>
    private readonly record struct Presence(int Sniff, Shard? Shard, int From, int Until, Vector3 At)
    {
        public bool IsBeside(Presence other) => Sniff == other.Sniff && Shard == other.Shard;
    }
    private readonly record struct Crowd(uint Entry, int Map);

    private readonly ILookup<Crowd, Presence> units;
    private readonly IReadOnlyDictionary<uint, IReadOnlyList<ICreature>> databaseSpawns;
    private readonly List<Dictionary<string, int>> deaths;

    /// <param name="events">of each sniff</param>
    /// <param name="creatures">of all sniffs</param>
    /// <param name="databaseSpawns">by the entry</param>
    public CrowdedPlaces(IEnumerable<IReadOnlyList<SniffEvent>> events, IEnumerable<SniffedObject> creatures, IReadOnlyDictionary<uint, IReadOnlyList<ICreature>> databaseSpawns)
    {
        this.databaseSpawns = databaseSpawns;
        // a dead one lies there for a while, when the next one is there already
        deaths = [.. events.Select(all => all.Where(e => e is { Type: SniffEventType.Death, Guid: not null }).GroupBy(e => e.Guid!).ToDictionary(g => g.Key, g => g.First().Packet))];
        units = creatures.Where(c => !c.IsSummon).SelectMany(c => PresencesOf(c).Select(p => (Crowd: new Crowd(c.Entry, c.Map), Presence: p))).ToLookup(p => p.Crowd, p => p.Presence);
    }

    /// <returns>null = no crowd, or more creatures were there at once than the database has</returns>
    public SeenCrowd? Find(SeenPlace place)
    {
        var item = place.Units[0];
        if (item.IsGameObject || !databaseSpawns.TryGetValue(item.Entry, out var spawns))
            return null;
        var known = spawns.Count(s => s.Map == item.Map && Vector3.Distance(place.Position, new Vector3(s.X, s.Y, s.Z)) <= AroundYards);
        if (known < LeastSpawns)
            return null;
        var around = units[new Crowd(item.Entry, item.Map)].Where(u => Vector3.Distance(place.Position, u.At) <= AroundYards).ToList();
        // the most are there when one more comes
        var atOnce = place.Units.SelectMany(PresencesOf).Max(own => around.Where(u => u.IsBeside(own) && u.From <= own.Until && u.Until >= own.From)
            .Select(u => Math.Max(u.From, own.From)).Distinct().Max(at => around.Count(u => u.IsBeside(own) && u.From <= at && u.Until >= at)));
        return atOnce <= known ? new SeenCrowd(atOnce, known) : null;
    }

    private IEnumerable<Presence> PresencesOf(SniffedObject unit)
    {
        foreach (var (sniff, info) in unit.Sightings)
        {
            if (info.FirstPosition is not { } at)
                continue;
            var until = info.DespawnPacket ?? info.LastPacket;
            if (deaths[sniff].TryGetValue(unit.GuidString, out var death))
                until = Math.Max(info.FirstPacket, Math.Min(until, death));
            yield return new Presence(sniff, unit.Shard, info.FirstPacket, until, new Vector3(at[0], at[1], at[2]));
        }
    }
}

/// <param name="AtOnce">the most which were around the place at the same time, this one too</param>
/// <param name="InDatabase">the spawns around the place</param>
public readonly record struct SeenCrowd(int AtOnce, int InDatabase);
