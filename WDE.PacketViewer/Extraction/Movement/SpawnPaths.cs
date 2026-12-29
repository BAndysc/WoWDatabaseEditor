using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.CoreVersion;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Formations;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Movement;

/// <param name="Id">the number of the point</param>
/// <param name="Position">where it is</param>
/// <param name="HasScript">something happens there already</param>
/// <param name="LacksFacing">the creature waits there, and looks where it came to: a point where it doesn't wait can have no facing</param>
/// <param name="WaitMs">how long the creature stays there</param>
/// <param name="HasFacing">it turns there</param>
public readonly record struct SpawnPathPoint(uint Id, Vector3 Position, bool HasScript, bool LacksFacing = false, uint WaitMs = 0, bool HasFacing = false);

/// <summary>A path in the database.</summary>
/// <param name="Table">where its points are</param>
/// <param name="Id">the key in the table: of the path, of the spawn or of the entry</param>
/// <param name="Points">in their order</param>
public sealed record SpawnPath(WaypointTables Table, uint Id, IReadOnlyList<SpawnPathPoint> Points)
{
    /// <summary>A stop is on a point only when it is so close.</summary>
    private const float SamePointYards = 3;

    /// <summary>The points where the creature makes the stop: a path can come there twice.</summary>
    public IReadOnlyList<SpawnPathPoint> PointsAt(Vector3 stop) => [.. Points.Where(p => Vector3.Distance(p.Position, stop) <= SamePointYards)
        .GroupBy(p => p.Position).OrderBy(p => Vector3.Distance(p.Key, stop)).Take(1).SelectMany(same => same)];
}

/// <summary>Finds the path which a spawn walks.</summary>
internal sealed class SpawnPaths(IDatabaseProvider database, IReadOnlyList<ICreaturePathAttachmentProvider> attachments)
{
    /// <summary>The path of the entry which spawns without an own one walk (CMaNGOS).</summary>
    private const uint DefaultPathOfEntry = 0;
    /// <summary>The orientation of a point without a facing (CMaNGOS).</summary>
    private const float NoFacing = 100;

    /// <param name="spawn">whose path it is</param>
    /// <param name="formations">of the database: some give a path to their leader</param>
    /// <returns>null = it has none</returns>
    public async Task<SpawnPath?> Of(ICreature spawn, SpawnFormations formations)
    {
        if (formations.Of(spawn.Guid) is { PathId: { } shared } place && place.Leader == spawn.Guid && await database.GetMangosWaypoints(shared) is { Count: > 0 } ofFormation)
            return new SpawnPath(WaypointTables.MangosWaypointPath, shared, [.. ofFormation.Select(p => new SpawnPathPoint(p.PointId, new Vector3(p.X, p.Y, p.Z), p.ScriptId != 0, p is { Orientation: NoFacing, WaitTime: > 0 }, (uint)p.WaitTime, p.Orientation != NoFacing))]);
        foreach (var attachment in attachments)
        {
            IBaseCreatureAddon? addon = await database.GetCreatureAddon(spawn.Entry, spawn.Guid);
            addon ??= await database.GetCreatureTemplateAddon(spawn.Entry);
            if (attachment.ResolveAttachedPathId(spawn.Guid, addon, spawn.MovementType) is not { } id)
                continue;
            if (attachment.PathTable != WaypointTables.MangosCreatureMovement)
                return await database.GetWaypointData(id) is { Count: > 0 } data
                    ? new SpawnPath(attachment.PathTable, id, [.. data.Select(p => new SpawnPathPoint(p.PointId, new Vector3(p.X, p.Y, p.Z), p.Action != 0, p is { Orientation: null, Delay: > 0 }, (uint)p.Delay, p.Orientation != null))]) : null;
            if (await database.GetMangosCreatureMovement(id) is { Count: > 0 } own)
                return new SpawnPath(attachment.PathTable, id, [.. own.Select(p => new SpawnPathPoint(p.PointId, new Vector3(p.X, p.Y, p.Z), p.ScriptId != 0, p is { Orientation: NoFacing, WaitTime: > 0 }, (uint)p.WaitTime, p.Orientation != NoFacing))]);
            if (await database.GetMangosCreatureMovementTemplate(spawn.Entry, DefaultPathOfEntry) is { Count: > 0 } ofEntry)
                return new SpawnPath(WaypointTables.MangosCreatureMovementTemplate, spawn.Entry, [.. ofEntry.Select(p => new SpawnPathPoint(p.PointId, new Vector3(p.X, p.Y, p.Z), p.ScriptId != 0, p is { Orientation: NoFacing, WaitTime: > 0 }, (uint)p.WaitTime, p.Orientation != NoFacing))]);
        }
        return null;
    }
}
