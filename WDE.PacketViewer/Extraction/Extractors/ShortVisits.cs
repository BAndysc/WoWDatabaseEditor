using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures which came while the player was there, and were gone again soon.</summary>
/// <param name="Count">of creatures</param>
/// <param name="MaxMs">how long the longest one stayed</param>
/// <param name="Summoner">the entry of the creature which summoned one, null = not known</param>
/// <param name="Spawns">how many of the entry are always there, in the database</param>
internal readonly record struct ShortVisits(int Count, long MaxMs, uint? Summoner, int Spawns)
{
    private const long ShortMs = 60 * Amounts.MsPerSecond;

    /// <param name="context">the sniffs</param>
    /// <param name="entry">of the creatures</param>
    /// <param name="creatures">the ones which count</param>
    /// <returns>null = at least one of them was there for longer</returns>
    public static ShortVisits? Find(SniffExtractionContext context, uint entry, IReadOnlyList<SniffedObject> creatures)
    {
        long longest = 0;
        foreach (var creature in creatures)
        {
            foreach (var (sniff, info) in creature.Sightings)
            {
                if (info is not { Spawned: true, TimesInRange: 0, DespawnPacket: { } gone })
                    return null;
                var events = context.Sniffs[sniff].Events;
                if (TimeOf(events, gone) - TimeOf(events, info.FirstPacket) is not { } stayed || stayed > ShortMs)
                    return null;
                longest = Math.Max(longest, stayed);
            }
        }
        var summoner = creatures.SelectMany(c => c.Sightings).Select(s => s.Sniff).Distinct().Select(i => context.Sniffs[i].ObjectsByGuid().SummonerOf(entry)).FirstOrDefault(s => s != null);
        return new ShortVisits(creatures.Count, longest, summoner, context.CreatureSpawns.TryGetValue(entry, out var spawns) ? spawns.Count : 0);
    }

    private static long? TimeOf(IReadOnlyList<SniffEvent> events, int packet) => events.FirstOfPacket(packet) is var i and >= 0 && i < events.Count ? events[i].TimeMs : null;

    public string Describe(ICachedDatabaseProvider database)
    {
        var by = Summoner is { } entry ? $", summoned by {database.GetCachedCreatureTemplate(entry)?.Name} ({entry})" : "";
        var note = Count == 1 ? $"It only came for {MaxMs.Seconds()}{by}" : $"All {Count} only came for a short time, up to {MaxMs.Seconds()}{by}";
        return Spawns == 0 ? note
            : $"{note}. The database has {Spawns} permanent {(Spawns == 1 ? "spawn" : "spawns")} of the entry as well: a script of the entry is played by {(Spawns == 1 ? "it" : "them")} too, so rather let who summons it do this";
    }
}
