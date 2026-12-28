using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The new paths of a scene. Creatures can go the same way together.</summary>
internal sealed class SmartScenePaths(IDatabaseProvider database, ISmartScriptDialect dialect, List<string> notes)
{
    /// <summary>The paths of a creature have ids from its entry * 100</summary>
    private const int PathsOfCreature = 100;

    private readonly List<(SceneRoute Route, bool Runs, uint Path)> paths = new();
    private readonly Dictionary<uint, uint> lastPaths = new();
    private readonly List<SniffScriptDraft> drafts = new();

    public IReadOnlyList<SniffScriptDraft> Drafts => drafts;

    public async Task<uint> Of(SceneStep step, SceneRoute route)
    {
        foreach (var known in paths)
            if (known.Runs == step.Runs && known.Route.Points.SequenceEqual(route.Points))
                return known.Path;
        var path = lastPaths[step.Entry] = await FindFree(step.Entry, lastPaths.TryGetValue(step.Entry, out var lastPath) ? lastPath + 1 : 0);
        paths.Add((route, step.Runs, path));
        drafts.AddRange(dialect.DraftPath(path, route, step.Runs));
        notes.Add($"{step.Entry} goes on a path of {route.Points.Count} points (packet {step.Packet}), " +
                  $"up to {route.Deviation:0} yd away from the straight line: the draft adds it as the path {path}{step.FacingAfterPath}");
        return path;
    }

    private async Task<uint> FindFree(uint entry, uint from)
    {
        var path = Math.Max(from, entry * PathsOfCreature);
        // (a core can have two tables of paths: the same id in both would be hard to tell apart)
        while ((await dialect.PathOf(database, path)).Count > 0 || (await dialect.MovementPathOf(database, path)).Count > 0)
            path++;
        return path;
    }
}
