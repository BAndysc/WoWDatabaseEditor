using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Tells which creatures walk on a path because of their script, and not because of their spawn.</summary>
internal sealed class ScriptedPaths(IDatabaseProvider database, ISmartScriptDialect? dialect = null, ICastsOfOtherScriptsProvider? otherScripts = null)
{
    /// <returns>why the spawn must not get a path, null = nothing tells that a script starts one</returns>
    public async Task<string?> WhyWithout(ICreature spawn)
    {
        if (await StartsPath(spawn))
            return "No path is written: its script starts one already, and with this one it would walk on two at once";
        if (await WaitingPath(spawn) is { } waiting)
            return $"No path is written: {waiting} has one already, which the spawn does not walk on its own. A script sends it there, e.g. of a gossip option, or of another creature: see sniff_scene_draft for what comes before it goes. " +
                   $"If nothing starts that path, the spawn only lacks its movement type";
        return null;
    }

    /// <summary>Rows of a path for a spawn which stands (CMaNGOS).</summary>
    /// <returns>the table, null = there are none</returns>
    private async Task<string?> WaitingPath(ICreature spawn)
    {
        if (spawn.MovementType.HasPath())
            return null;
        if (await database.GetMangosCreatureMovement(spawn.Guid) is { Count: > 1 })
            return $"{MangosMovementTables.OfSpawn} {spawn.Guid}";
        return await database.GetMangosCreatureMovementTemplate(spawn.Entry, null) is { Count: > 1 } ? $"{MangosMovementTables.OfEntry} {spawn.Entry}" : null;
    }

    /// <summary>A path which the script of a spawn starts.</summary>
    /// <param name="Spawn">null = the script of the entry</param>
    /// <param name="Points">at least one</param>
    public readonly record struct StartedPath(uint? Spawn, IReadOnlyList<Vector3> Points);

    /// <summary>The paths which the scripts of the creature itself start.</summary>
    /// <param name="entry">of the creature</param>
    /// <param name="spawns">the guids of its spawns</param>
    public async Task<List<StartedPath>> StartedBy(uint entry, IReadOnlyCollection<uint> spawns)
    {
        var result = new List<StartedPath>();
        if (dialect == null || spawns.Count == 0)
            return result;
        await Add(null, (int)entry);
        if (otherScripts != null)
            foreach (var spawn in (await otherScripts.Of(entry, spawns, [])).Spawns)
                await Add(spawn, -(int)spawn);
        return result;

        async Task Add(uint? spawn, int script)
        {
            foreach (var line in await LinesOf(entry, script))
            {
                var points = (SmartActionType)line.ActionType switch
                {
                    SmartActionType.WaypointStart => await dialect.PathOf(database, (uint)line.ActionParam2),
                    SmartActionType.MovementPathStart => await dialect.MovementPathOf(database, (uint)line.ActionParam1),
                    _ => []
                };
                if (points.Count > 0)
                    result.Add(new StartedPath(spawn, [.. points.Select(p => new Vector3(p.Position.X, p.Position.Y, p.Position.Z))]));
            }
        }
    }

    private async Task<bool> StartsPath(ICreature spawn)
    {
        // a script of the spawn replaces the one of the entry
        var lines = await LinesOf(spawn.Entry, -(int)spawn.Guid);
        if (lines.Count == 0)
            lines = await LinesOf(spawn.Entry, (int)spawn.Entry);
        return lines.Any(l => (SmartActionType)l.ActionType is SmartActionType.WaypointStart or SmartActionType.MovementPathStart);
    }

    /// <summary>The script of a creature, with the timed lists which it starts.</summary>
    private async Task<List<ISmartScriptLine>> LinesOf(uint entry, int script)
    {
        List<ISmartScriptLine> lines = [.. await database.GetScriptForAsync(entry, script, SmartScriptType.Creature)];
        var known = new HashSet<long>();
        // (a list can start other lists, their lines are added while this goes on)
        for (int i = 0; i < lines.Count; ++i)
            foreach (var list in ListsOf(lines[i]))
                if (list != 0 && known.Add(list))
                    lines.AddRange(await database.GetScriptForAsync(entry, (int)list, SmartScriptType.TimedActionList));
        return lines;
    }

    /// <summary>Of a range, more are a mistake in the script.</summary>
    private const int MostLists = 100;

    private static IEnumerable<long> ListsOf(ISmartScriptLine line) => (SmartActionType)line.ActionType switch
    {
        SmartActionType.CallTimedActionList => [line.ActionParam1],
        SmartActionType.CallRandomTimedActionList => [line.ActionParam1, line.ActionParam2, line.ActionParam3, line.ActionParam4, line.ActionParam5, line.ActionParam6],
        SmartActionType.CallRandomRangeTimedActionList => Enumerable.Range((int)line.ActionParam1, (int)Math.Clamp(line.ActionParam2 - line.ActionParam1 + 1, 0, MostLists)).Select(list => (long)list),
        _ => []
    };
}
