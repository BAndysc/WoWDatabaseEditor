using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What the long ways of all cores have in common.</summary>
internal static class SceneWay
{
    /// <summary>Before a shorter one is over the scripts can wait.</summary>
    private const int MinMs = 10000;
    /// <summary>What is done so shortly before the end is done there, and what comes so close to a point is done at it.</summary>
    public const int SamePlaceMs = 750;

    /// <summary>When somebody else does something on the way, a script waits that long for it. What comes later starts at a point, too.</summary>
    public const int LongPauseMs = 5000;

    /// <summary>The actor goes a long way in one piece, and something is done on it or at the end.</summary>
    /// <param name="steps">of the scene, or only the ones of the actor</param>
    /// <param name="index">of the move</param>
    /// <param name="route">where it goes</param>
    public static bool IsLong(IReadOnlyList<SceneStep> steps, int index, [NotNullWhen(true)] out SceneRoute? route)
    {
        var step = steps[index];
        route = step.Route ?? step.StraightWay;
        if (route == null || step is not { Kind: SceneStepKind.Move, MovesMs: >= MinMs })
            return false;
        for (int i = index + 1; i < steps.Count; ++i)
            if (steps[i].Entry == step.Entry && steps[i].Number == step.Number && steps[i].Kind is SceneStepKind.Move or SceneStepKind.Jump && steps[i].Time < step.Time + step.MovesMs - SamePlaceMs)
                return false;
        return steps[^1].Time > step.Time + SamePlaceMs;
    }

    public static string Describe(SceneStep step, string path) => $"{step.Entry} goes a long way (packet {step.Packet}): the draft adds it as the {path}{step.FacingAfterPath}. " +
        "What it does on the way and at the end starts at the points, so a fight on the way delays it as well";
}

/// <summary>A long way of an actor, with the scripts which start at its points. A fight on the way delays them, too: what
/// waits for the usual time instead would come too early.</summary>
/// <typeparam name="TScript">what the core starts at a point</typeparam>
/// <param name="route">where it goes</param>
/// <param name="path">the id of its path</param>
/// <param name="start">when it leaves</param>
/// <param name="arrives">when it is at the end</param>
internal sealed class SceneWay<TScript>(SceneRoute route, long path, long start, long arrives) where TScript : struct
{
    private sealed record Point(ScenePosition Position, long Time)
    {
        public TScript? Script { get; set; }
    }

    private readonly List<Point> points = PointsOf(route, start, arrives);

    public long Path => path;
    /// <summary>With the points which the scripts need.</summary>
    public SceneRoute Route => route with { Points = [.. points.Select(p => p.Position)] };
    /// <summary>Of each point, null = none.</summary>
    public IReadOnlyList<TScript?> Scripts => [.. points.Select(p => p.Script)];

    public bool IsAtEnd(long time) => time >= arrives - SceneWay.SamePlaceMs;

    /// <summary>The point where it is at the time gets the script, a new one when there is none.</summary>
    /// <returns>when it is there</returns>
    public long StartAt(long time, TScript script)
    {
        var point = IsAtEnd(time) ? points[^1] : points.Where(p => p.Script == null && Math.Abs(p.Time - time) <= SceneWay.SamePlaceMs).MinBy(p => Math.Abs(p.Time - time)) ?? Insert(time);
        point.Script = script;
        return point.Time;
    }

    private Point Insert(long time)
    {
        var next = points.FindIndex(p => p.Time > time);
        var (from, leaves) = next == 0 ? (route.From, start) : (points[next - 1].Position, points[next - 1].Time);
        var point = new Point(from.Towards(points[next].Position, (float)(time - leaves) / (points[next].Time - leaves)), time);
        points.Insert(next, point);
        return point;
    }

    /// <summary>It is equally fast all the way.</summary>
    private static List<Point> PointsOf(SceneRoute route, long start, long arrives)
    {
        var lengths = new float[route.Points.Count];
        for (int i = 0; i < lengths.Length; ++i)
            lengths[i] = i == 0 ? route.From.DistanceTo(route.Points[0]) : lengths[i - 1] + route.Points[i - 1].DistanceTo(route.Points[i]);
        return [.. route.Points.Select((position, i) => new Point(position, start + (long)((arrives - start) * (double)(lengths[i] / lengths[^1]))))];
    }
}
