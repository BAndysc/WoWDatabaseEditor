using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What a creature does when it comes to a point of its path.</summary>
internal readonly record struct SmartPathScript(List<SmartAction> Actions);

/// <summary>How fast a creature moves, in yards per second.</summary>
/// <param name="Usual">the one of the template</param>
/// <param name="Own">of the move, null = the usual one</param>
internal readonly record struct MoveSpeed(float Usual, float? Own);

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
        route = await WithSpeed(step, route);
        var path = await NextFree(step.Entry);
        paths.Add((route, step.Runs, path));
        drafts.AddRange(dialect.DraftPath(path, route, step.Runs));
        notes.Add($"{step.Entry} goes on a path of {route.Points.Count} points (packet {step.Packet}), " +
                  $"up to {route.Deviation:0} yd away from the straight line: the draft adds it as the path {path}{step.FacingAfterPath}{WhatItNeeds(route)}");
        return path;
    }

    private string WhatItNeeds(SceneRoute route) => dialect.HasCurvedPaths ? route.WhatACurveNeeds : "";

    /// <summary>One which nobody else uses: scripts start at its points.</summary>
    public async Task<SceneWay<SmartPathScript>> LongWayOf(SceneStep step, SceneRoute route)
    {
        route = await WithSpeed(step, route);
        var path = await NextFree(step.Entry);
        var way = new SceneWay<SmartPathScript>(route, path, step.Time, step.Time + step.MovesMs);
        notes.Add(SceneWay.Describe(step, $"path {path}") + WhatItNeeds(route));
        return way;
    }

    /// <summary>A shorter or faster move tells no speed.</summary>
    private const int LeastMoveMs = 1000;

    /// <summary>What the script has to set before a move: a path can have its own speed.</summary>
    /// <param name="step">the move</param>
    public async Task<MoveSpeed> SpeedOf(SceneStep step)
    {
        var template = await database.GetCreatureTemplate(step.Entry);
        var usual = PathTravel.SpeedOf(step.Runs, template);
        return new MoveSpeed(usual, (step.Route == null || !dialect.HasPathSpeeds) && (step.Route ?? step.StraightWay) is { } way && step.MovesMs >= LeastMoveMs && way.Speed is > 0 and var own && SceneVerifier.IsOtherSpeed(usual, own) ? own : null);
    }

    private async Task<SceneRoute> WithSpeed(SceneStep step, SceneRoute route)
    {
        var template = await database.GetCreatureTemplate(step.Entry);
        route = route.For(template, step.Runs);
        if (route.HasOwnSpeed && dialect.HasPathSpeeds)
            notes.Add($"{step.Entry} goes {route.Speed:0.#} yd/s (packet {step.Packet}), and usually {PathTravel.SpeedOf(step.Runs, template):0.#} yd/s: its path has the speed");
        return route;
    }

    /// <summary>All of its scripts are written.</summary>
    public IEnumerable<SmartEvent> Finish(SceneWay<SmartPathScript> way, bool runs)
    {
        var path = (uint)way.Path;
        drafts.AddRange(dialect.DraftPath(path, way.Route, runs));
        var scripts = way.Scripts;
        for (int point = 1; point <= scripts.Count; ++point)
            if (scripts[point - 1] is { } script)
                yield return (point == scripts.Count ? dialect.PathEnded(path, point) : new SmartEvent { Id = dialect.PathPointReached, Params = [point, path] }) with { Actions = script.Actions };
    }

    private async Task<uint> NextFree(uint entry) => lastPaths[entry] = await FindFree(entry, lastPaths.TryGetValue(entry, out var lastPath) ? lastPath + 1 : 0);

    private async Task<uint> FindFree(uint entry, uint from)
    {
        var path = Math.Max(from, entry * PathsOfCreature);
        // (a core can have two tables of paths: the same id in both would be hard to tell apart)
        while ((await dialect.PathOf(database, path)).Count > 0 || (await dialect.MovementPathOf(database, path)).Count > 0)
            path++;
        return path;
    }
}
