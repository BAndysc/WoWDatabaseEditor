using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>The phases in which something was seen.</summary>
internal sealed class SpawnPhases(SniffExtractionContext context, IPhaseStore store)
{
    /// <summary>In yards.</summary>
    private const float Around = 100;
    /// <summary>Fewer can be special ones.</summary>
    private const int EnoughAround = 3;

    private readonly List<List<SniffEvent>> shifts = [.. context.Sniffs.Select(s => s.Events.Where(e => e.Type == SniffEventType.PhaseShift).ToList())];

    /// <returns>the ones it came or went with, or else the ones of the player at that time</returns>
    public List<uint> Of(SniffedObject item)
    {
        if (FoundFor(item) is { } found)
            return found;
        var (sniff, info) = item.Sightings[0];
        var shift = shifts[sniff].LastOrDefault(e => e.Packet <= info.FirstPacket);
        return shift != null ? PhasesOf(shift) : [];
    }

    /// <summary>It went away together with a phase, but the player had others before, one after another, and it was in sight all the time: it is in
    /// each of them.</summary>
    /// <returns>null = it is only known to be in one</returns>
    public List<uint>? AllOf(SniffedObject item)
    {
        if (FoundFor(item) is not [var last])
            return null;
        var stay = new StayInPhases(last, PhasesOf);
        foreach (var (sniff, _) in item.Sightings)
            stay.Add(context.Sniffs[sniff].EventsByGuid[item.GuidString], shifts[sniff]);
        return stay.All;
    }

    private List<uint> PhasesOf(SniffEvent shift) => shift.Phases?.Where(p => p != 0 && p != PlayerPhases.Default && store.IsCosmetic(p) != true).Distinct().ToList() ?? [];

    /// <summary>The phase of most spawns of the database which were seen around the place.</summary>
    /// <returns>0 = they have none, null = there are too few</returns>
    public uint? UsualAround(SniffedObject item, Vector3 position) => UsualAround(item, position, spawn => spawn.PhaseId is { Count: > 0 } phases ? (uint)phases[0] : 0);

    /// <summary>The same for the cores with masks.</summary>
    /// <returns>null = there are too few</returns>
    public uint? UsualMaskAround(SniffedObject item, Vector3 position) => UsualAround(item, position, spawn => spawn.PhaseMask ?? 0) is > 0 and var mask ? mask : null;

    private uint? UsualAround(SniffedObject item, Vector3 position, Func<ICreature, uint> phaseOf)
    {
        var around = context.Creatures.Where(c => c.DatabaseCreature is { } spawn && c.Map == item.Map && Vector3.Distance(new Vector3(spawn.X, spawn.Y, spawn.Z), position) <= Around)
            .DistinctBy(c => c.DatabaseGuid).GroupBy(c => phaseOf(c.DatabaseCreature!)).Select(g => (Phase: g.Key, Count: g.Count())).ToList();
        var all = around.Sum(p => p.Count);
        return all >= EnoughAround && around.MaxBy(p => p.Count) is var most && most.Count * 2 > all ? most.Phase : null;
    }

    /// <summary>What a spawn gets which everybody sees: some databases write the default phase, others none.</summary>
    public List<uint> ForEverybody(int map)
    {
        var (withDefault, without) = (0, 0);
        foreach (var spawn in context.CreatureSpawns.Values.SelectMany(spawns => spawns).Where(s => s.Map == map))
            if (spawn.PhaseId is not { Count: > 0 } phases || phases[0] == 0)
                without++;
            else if (phases[0] == PlayerPhases.Default)
                withDefault++;
        return withDefault > without ? [PlayerPhases.Default] : [];
    }

    /// <summary>The database has spawns of the phase around: they were seen, too.</summary>
    public bool IsUsed(uint phase, int map) => context.CreatureSpawns.Values.Any(spawns => spawns.Any(s => s.Map == map && s.PhaseId is { } phases && phases.Contains((int)phase)));

    /// <returns>null = it didn't come or go with a phase</returns>
    public static List<uint>? FoundFor(SniffedObject item) =>
        item.Sightings.Select(s => s.Info.Phases).Where(p => p != null).MinBy(p => p!.Count);
}
