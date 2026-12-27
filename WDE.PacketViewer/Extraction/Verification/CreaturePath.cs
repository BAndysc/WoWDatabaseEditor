using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>The script starts when the creature is at the point, and the pause too.</summary>
public readonly record struct PathPoint(ScenePosition Position, int WaitMs, long Script);

/// <summary>A path of the creatures of an entry, or without one a path of waypoint_path, which all can use (CMaNGOS).</summary>
public readonly record struct CreaturePath(uint? Entry, long Id)
{
    /// <summary>Yards in a second, for a creature with the speed 1.</summary>
    public const float WalkSpeed = 2.5f, RunSpeed = 7;

    public override string ToString() => Entry is { } entry ? $"creature_movement_template {entry} path {Id}" : $"waypoint_path {Id}";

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

    /// <summary>The paths of the entry which start the scripts, by the script.</summary>
    public static async Task<IReadOnlyDictionary<long, CreaturePath>> WithScripts(IMySqlExecutor executor, uint entry, IReadOnlyCollection<long> scripts)
    {
        var rows = await executor.ExecuteSelectSql($"SELECT `ScriptId`, `PathId` FROM `creature_movement_template` WHERE `Entry` = {entry} AND `ScriptId` IN ({string.Join(", ", scripts)}) ORDER BY `PathId`, `Point`");
        var result = new Dictionary<long, CreaturePath>();
        foreach (var row in rows)
            result.TryAdd(Convert.ToInt64(rows.Value(row, 0)), new CreaturePath(entry, Convert.ToInt64(rows.Value(row, 1))));
        return result;
    }
}
