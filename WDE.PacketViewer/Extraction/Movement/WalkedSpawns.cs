using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>The spawns without a path of their own on the path of a creature, though nobody saw them: where a walker is seen depends on the time, so it is one of them.</summary>
internal static class WalkedSpawns
{
    /// <summary>So close to the path a spawn is on it.</summary>
    private const float OnPath = 3;

    /// <summary>Those which stand still.</summary>
    /// <param name="context">of the sniffs</param>
    /// <param name="walker">the creature</param>
    /// <param name="path">which it walks</param>
    /// <returns>the closest one first</returns>
    public static List<ICreature> Find(SniffExtractionContext context, SniffedObject walker, PatrolPath path) => Find(context, walker, path, s => s.MovementType == MovementType.Idle);

    /// <summary>The others which were not seen, though somebody goes through their place: they were perhaps added for the same creature, once for each place where it was seen.</summary>
    /// <param name="context">of the sniffs</param>
    /// <param name="walker">the creature</param>
    /// <param name="path">which it walks</param>
    /// <param name="owner">the guid of its spawn</param>
    public static List<ICreature> Doubles(SniffExtractionContext context, SniffedObject walker, PatrolPath path, uint owner) =>
        path.Shape == PatrolShape.Partial ? [] : Find(context, walker, path, s => s.Guid != owner && !s.MovementType.HasPath());

    private static List<ICreature> Find(SniffExtractionContext context, SniffedObject walker, PatrolPath path, Func<ICreature, bool> isWanted)
    {
        var seen = context.Creatures.Where(c => c.Entry == walker.Entry).Select(c => c.DatabaseGuid).ToHashSet();
        return context.CreatureSpawns[walker.Entry].Where(s => s.Map == walker.Map && isWanted(s) && walker.CanBeIn(s.PhaseId) && !seen.Contains(s.Guid) && !walker.AlternativeSpawns.Contains(s.Guid))
            .Select(s => (Spawn: s, Yards: path.DistanceTo(new Vector3(s.X, s.Y, s.Z)))).Where(s => s.Yards <= OnPath && !context.IsSpotTakenFrom(walker, new Vector3(s.Spawn.X, s.Spawn.Y, s.Spawn.Z))).OrderBy(s => s.Yards).Select(s => s.Spawn).ToList();
    }
}
