using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction;

/// <summary>A spawn of the database which stands at another place in the sniff.</summary>
/// <param name="Spawn">of the same entry</param>
/// <param name="Yards">how far away</param>
/// <param name="IsOnly">the entry has no other spawn on the map, and never two were seen at once</param>
internal readonly record struct MisplacedSpawn(ICreature Spawn, float Yards, bool IsOnly);

/// <summary>Tells the spawns which only have a wrong position: a new spawn next to them would double the creature.</summary>
/// <param name="creatures">which were seen</param>
/// <param name="spawnsOfEntry">of the database</param>
/// <param name="places">where something without a spawn was seen</param>
internal sealed class MisplacedSpawns(IReadOnlyList<SniffedObject> creatures, IReadOnlyDictionary<uint, IReadOnlyList<ICreature>> spawnsOfEntry, IReadOnlyList<SeenPlace> places)
{
    /// <summary>In yards: further away it is as often another spawn, and the one of the database was dead. (Up to that distance other databases with a spawn at the
    /// new place have none at the old one, 16 of 20 times)</summary>
    private const float Close = 20, CloseOfOnly = 30;

    private readonly HashSet<uint> matched = creatures.Where(c => c.DatabaseCreature != null).Select(c => c.DatabaseCreature!.Guid).ToHashSet();
    private readonly ILookup<uint, SniffedObject> ofEntry = creatures.ToLookup(c => c.Entry);
    private readonly ILookup<uint, SeenPlace> placesOfEntry = places.Where(p => !p.Units[0].IsGameObject).ToLookup(p => p.Units[0].Entry);

    private readonly OccupiedSpots occupied = new(creatures, unit => (spawnsOfEntry.GetValueOrDefault(unit.Entry) ?? []).Where(s => s.Map == unit.Map).Select(PositionOf));

    /// <returns>null = there is none, or another place is closer to it</returns>
    public MisplacedSpawn? Find(SeenPlace place)
    {
        var item = place.Units[0];
        if (place.Units.Exists(u => u.Moves > 0))
            return null;
        var spawns = spawnsOfEntry.GetValueOrDefault(item.Entry)?.Where(s => s.Map == item.Map && item.CanBeIn(s.PhaseId)).ToList() ?? [];
        // (who walks can be anywhere, one with several entries can be the other one)
        if (spawns.Where(s => !matched.Contains(s.Guid)).MinBy(s => Yards(s, place)) is not { MovementType: MovementType.Idle } spawn || spawn is ChosenCreature
            || SniffExtractionContext.PhasePenalty(SpawnPhases.FoundFor(item), spawn.PhaseId) > 0 || occupied.IsTakenFrom(item, PositionOf(spawn)))
            return null;
        var isOnly = spawns.Count == 1 && !IsSeenTwiceAtOnce(place);
        var yards = Yards(spawn, place);
        return yards <= (isOnly ? CloseOfOnly : Close) && placesOfEntry[item.Entry].All(p => p == place || p.Units[0].Map != item.Map || Yards(spawn, p) > yards)
            ? new MisplacedSpawn(spawn, yards, isOnly) : null;
    }

    private bool IsSeenTwiceAtOnce(SeenPlace place) => ofEntry[place.Units[0].Entry].Any(o => !place.Units.Contains(o) && place.Units.Exists(u => SniffExtractionContext.Overlap(u, o)));

    private static float Yards(ICreature spawn, SeenPlace place) => Vector3.Distance(PositionOf(spawn), place.Position);

    private static Vector3 PositionOf(ICreature spawn) => new(spawn.X, spawn.Y, spawn.Z);
}
