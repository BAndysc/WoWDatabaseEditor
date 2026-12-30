using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction;

/// <summary>Finds the critter of another kind which lives where a new one was seen: servers often choose one of several for a spot.</summary>
/// <param name="creatures">all which were seen</param>
/// <param name="spawnsOfEntry">of the database</param>
/// <param name="isCritter">tells it for an entry</param>
internal sealed class CritterSpots(IReadOnlyList<SniffedObject> creatures, IReadOnlyDictionary<uint, IReadOnlyList<ICreature>> spawnsOfEntry, Func<uint, bool> isCritter)
{
    private readonly ILookup<uint, SniffedObject> unitsOfSpawn = creatures.Where(c => c.DatabaseCreature != null).ToLookup(c => c.DatabaseCreature!.Guid);
    private readonly List<ICreature> wandering = [.. spawnsOfEntry.Where(e => isCritter(e.Key)).SelectMany(e => e.Value).Where(s => s is { MovementType: MovementType.Random, WanderDistance: > 0 })];

    /// <returns>the closest spawn of another entry which wanders over the place, and was not seen while the new one was there. null = there is none</returns>
    public ICreature? Find(SeenPlace place)
    {
        var item = place.Units[0];
        return !isCritter(item.Entry) ? null : wandering
            .Where(s => s.Entry != item.Entry && s.Map == item.Map && Yards(s) <= s.WanderDistance && item.CanBeIn(s.PhaseId)
                && !unitsOfSpawn[s.Guid].Any(seen => place.Units.Exists(u => SniffExtractionContext.Overlap(seen, u))))
            .MinBy(Yards);

        float Yards(ICreature spawn) => Vector3.Distance(new Vector3(spawn.X, spawn.Y, spawn.Z), place.Position);
    }
}
