using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction;

/// <summary>A spawn which was not back though it should have been, and somebody saw its place.</summary>
/// <param name="Unit">guid of the one which was gone</param>
/// <param name="Spawn">in the database</param>
/// <param name="AtLeastSeconds">it was gone for so long for sure</param>
/// <param name="AtMostSeconds">then one was there, null = never seen again</param>
/// <param name="Packet">when it went</param>
/// <param name="Watcher">guid of the one next to its place which was in sight without it</param>
public readonly record struct LateRespawn(string Unit, ICreature Spawn, int AtLeastSeconds, int? AtMostSeconds, int Packet, string Watcher);

/// <summary>Finds creatures whose place was in sight without them for longer than the database lets them be away.</summary>
public static class LateRespawns
{
    /// <summary>In yards: who stands so close comes into sight together with the place.</summary>
    private const float NextTo = 10;
    /// <summary>Servers add up to a half, so that not all come back at once.</summary>
    private const float MostLater = 1.5f;
    /// <summary>The server looks for what has to come back only now and then.</summary>
    private const int LatencySeconds = 10;

    private readonly record struct Span(long From, long To);

    /// <param name="sniffs">the events of each</param>
    /// <param name="all">creatures and gameobjects of them</param>
    public static List<LateRespawn> Find(IReadOnlyList<IReadOnlyList<SniffEvent>> sniffs, IReadOnlyCollection<SniffedObject> all)
    {
        List<LateRespawn> result = [];
        for (int sniff = 0; sniff < sniffs.Count; ++sniff)
        {
            var units = all.Where(u => u.Sightings.Exists(s => s.Sniff == sniff)).ToDictionary(u => u.GuidString);
            var inSight = SpansOf(sniffs[sniff], units);
            var watchers = units.Values.Where(u => u is { IsSummon: false, Moves: 0, Position: not null } && inSight.ContainsKey(u.GuidString)).ToLookup(u => u.Map);
            var ofEntry = units.Values.Where(u => !u.IsGameObject).ToLookup(u => (u.Entry, u.Map));
            foreach (var e in sniffs[sniff])
            {
                if (e.Type is not (SniffEventType.Death or SniffEventType.Despawn) || e.Guid == null || !units.TryGetValue(e.Guid, out var unit) || unit.IsSummon ||
                    unit.DatabaseCreature is not { Respawn: { IsKnown: true } known } spawn || spawn.MovementType.HasPath())
                    continue;
                // (any one of the entry can be the new one: it goes to another place before somebody sees it)
                var back = ofEntry[(unit.Entry, unit.Map)].Where(u => inSight.ContainsKey(u.GuidString)).SelectMany(u => inSight[u.GuidString]).Where(s => s.From > e.TimeMs).Select(s => (long?)s.From).Min();
                var due = e.TimeMs + (long)((known.Max * MostLater + LatencySeconds) * 1000);
                if (back <= due)
                    continue;
                var place = new Vector3(spawn.X, spawn.Y, spawn.Z);
                var watched = from w in watchers[unit.Map]
                    where w != unit && w.Entry != unit.Entry && Vector3.Distance(w.Position!.Value, place) <= NextTo
                        // (in another phase there are others)
                        && inSight[w.GuidString].Exists(s => s.From < e.TimeMs && s.To >= e.TimeMs)
                    from s in inSight[w.GuidString]
                    where s.To > e.TimeMs
                    orderby s.From
                    select (Span: s, w.GuidString);
                // (who leaves on its own can come and go again while nobody looks)
                var stays = e.Type == SniffEventType.Death ? long.MaxValue : inSight[e.Guid].Where(s => s.To == e.TimeMs).Select(s => s.To - s.From).DefaultIfEmpty().Max();
                var (seen, watcher) = (e.TimeMs, "");
                foreach (var (span, guid) in watched)
                    if (span.From - seen > stays || span.From >= back)
                        break;
                    else if (Math.Min(span.To, back ?? long.MaxValue) is var until && until > seen)
                        (seen, watcher) = (until, guid);
                if (seen > due)
                    result.Add(new LateRespawn(e.Guid, spawn, (int)((seen - e.TimeMs) / 1000), back is { } at ? (int)((at - e.TimeMs) / 1000) : null, e.Packet, watcher));
            }
        }
        return result;
    }

    /// <summary>When each one was there, alive, and in sight.</summary>
    private static Dictionary<string, List<Span>> SpansOf(IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffedObject> units)
    {
        var result = new Dictionary<string, List<Span>>();
        var since = new Dictionary<string, long>();
        foreach (var e in events)
            if (e.Guid == null || !units.ContainsKey(e.Guid))
                continue;
            else if (e.Type is SniffEventType.Spawn or SniffEventType.InRange)
                since.TryAdd(e.Guid, e.TimeMs);
            else if (e.Type is SniffEventType.Despawn or SniffEventType.OutOfRange or SniffEventType.Death && since.Remove(e.Guid, out var from))
                Add(e.Guid, new Span(from, e.TimeMs));
        var end = events.Count == 0 ? 0 : events[^1].TimeMs;
        foreach (var (guid, from) in since)
            Add(guid, new Span(from, end));
        return result;

        void Add(string guid, Span span)
        {
            if (!result.TryGetValue(guid, out var spans))
                result[guid] = spans = [];
            spans.Add(span);
        }
    }
}
