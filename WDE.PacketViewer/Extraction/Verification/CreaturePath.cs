using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>The script starts when the creature is at the point, and the pause too.</summary>
public readonly record struct PathPoint(ScenePosition Position, int WaitMs, long Script);

/// <summary>A way of which only the distance and the speed are known.</summary>
/// <param name="Arrival">when the creature is there</param>
/// <param name="UnsureMs">so much the estimate adds to the range of the time</param>
public readonly record struct EstimatedTravel(TimeRange Arrival, long UnsureMs);

/// <summary>How long creatures need from one place to another.</summary>
public static class PathTravel
{
    /// <summary>Yards in a second, for a creature with the speed 1.</summary>
    public const float WalkSpeed = 2.5f, RunSpeed = 7;
    /// <summary>A path is not walked as exactly as it is computed, in percent.</summary>
    private const int Tolerance = 15;

    /// <summary>In yards per second.</summary>
    public static float SpeedOf(bool isRunning, ICreatureTemplate? template) => isRunning ? RunSpeed * FactorOf(template?.SpeedRun) : WalkSpeed * FactorOf(template?.SpeedWalk);

    public static TimeRange TimeOf(float yards, bool isRunning, ICreatureTemplate? template) => TimeOf(yards, SpeedOf(isRunning, template));

    public static TimeRange TimeOf(float yards, float speed)
    {
        var travel = (int)(yards / speed * 1000);
        return new TimeRange(travel * (100 - Tolerance) / 100, travel * (100 + Tolerance) / 100);
    }

    /// <summary>0 = the one of its model.</summary>
    private static float FactorOf(float? template) => template is > 0 and var factor ? factor : 1;

    /// <summary>A creature which is so far away from its path does not come from its spawn: something summons it.</summary>
    private const float MaxSpawnYards = 150;

    /// <summary>Where a creature stands before it goes. One which appears in the scene is where the sniff shows it: its spawns in the database are other ones.</summary>
    /// <param name="database">with the spawns</param>
    /// <param name="seen">where the actors are in the sniff, null = not known</param>
    /// <param name="entry">of the creature</param>
    /// <param name="firstPoint">of its way</param>
    /// <returns>null = not known</returns>
    public static async Task<ScenePosition?> StartOf(IDatabaseProvider database, ActorPlaces? seen, uint entry, ScenePosition firstPoint) =>
        seen?.SpawnOf(entry) != null && seen.StartOf(entry) is { } appeared ? appeared : await SpawnOf(database, entry, firstPoint) ?? seen?.StartOf(entry);

    /// <returns>null = the creature has no spawn near the path, or many: nothing tells where it comes from</returns>
    private static async Task<ScenePosition?> SpawnOf(IDatabaseProvider database, uint entry, ScenePosition firstPoint) =>
        await database.GetSpawnsOfCreatureAsync(entry) is { Count: 1 } spawns && new ScenePosition(spawns[0].X, spawns[0].Y, spawns[0].Z) is var spawn
            && spawn.DistanceTo(firstPoint) <= MaxSpawnYards ? spawn : null;
}

/// <summary>A path of the creatures of an entry, or without one a path of waypoint_path, which all can use (CMaNGOS).</summary>
public readonly record struct CreaturePath(uint? Entry, long Id)
{
    public override string ToString() => Entry is { } entry ? $"creature_movement_template {entry} path {Id}" : $"waypoint_path {Id}";

    /// <summary>Its points, when a draft adds it.</summary>
    public IReadOnlyList<PathPoint> Read(ScriptDrafts drafts)
    {
        var (entry, id) = (Entry ?? 0, Id);
        return [.. drafts.RowsOf<MangosPathPoint>(entry != 0 ? MangosMovementTables.OfEntry : MangosMovementTables.OfFormation).Where(r => r.Entry == entry && r.PathId == id).OrderBy(r => r.Point)
            .Select(r => new PathPoint(new ScenePosition(r.X, r.Y, r.Z), r.WaitTime, r.ScriptId))];
    }

    public async Task<IReadOnlyList<PathPoint>> Read(IMySqlExecutor executor)
    {
        var from = Entry is { } entry ? $"`creature_movement_template` WHERE `Entry` = {entry} AND `PathId` = {Id}" : $"`waypoint_path` WHERE `PathId` = {Id}";
        var rows = await executor.ExecuteSelectSql($"SELECT `PositionX`, `PositionY`, `PositionZ`, `WaitTime`, `ScriptId` FROM {from} ORDER BY `Point`");
        return [.. rows.Select(row =>
        {
            float Coordinate(int column) => Convert.ToSingle(rows.Value(row, column));
            return new PathPoint(new ScenePosition(Coordinate(0), Coordinate(1), Coordinate(2)), Convert.ToInt32(rows.Value(row, 3)), Convert.ToInt64(rows.Value(row, 4)));
        })];
    }

    /// <summary>The paths of the entry which start the scripts, by the script. The ones of the drafts come first.</summary>
    public static async Task<IReadOnlyDictionary<long, CreaturePath>> WithScripts(IMySqlExecutor executor, uint entry, IReadOnlyCollection<long> scripts, ScriptDrafts drafts)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `ScriptId`, `PathId` FROM `creature_movement_template` WHERE `Entry` = {entry} AND `ScriptId` IN " +
            $"({string.Join(", ", scripts)}) ORDER BY `PathId`, `Point`");
        var result = new Dictionary<long, CreaturePath>();
        foreach (var point in drafts.RowsOf<MangosPathPoint>(MangosMovementTables.OfEntry).Where(p => p.Entry == entry && scripts.Contains(p.ScriptId)).OrderBy(p => p.PathId).ThenBy(p => p.Point))
            result.TryAdd(point.ScriptId, new CreaturePath(entry, point.PathId));
        foreach (var row in rows)
            result.TryAdd(Convert.ToInt64(rows.Value(row, 0)), new CreaturePath(entry, Convert.ToInt64(rows.Value(row, 1))));
        return result;
    }
}
