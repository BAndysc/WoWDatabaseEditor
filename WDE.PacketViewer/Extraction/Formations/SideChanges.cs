using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction.Formations;

/// <summary>Where a follower walked once which changes to the other side of its leader whenever that turns back: it stays on one side of the way.</summary>
/// <param name="Position">of the leader</param>
/// <param name="Heading">of the leader, in radians</param>
/// <param name="Left">yards to the left of the leader, negative = to the right</param>
public readonly record struct SeenSide(Vector3 Position, float Heading, float Left);

/// <param name="First">the index of the point at one end of the path</param>
/// <param name="Second">at the other end</param>
public readonly record struct PathEnds(int First, int Second)
{
    private const float SamePlace = 0.1f;

    /// <summary>The two points where the unit turns back.</summary>
    /// <param name="points">there and back, the last one is followed by the first one</param>
    /// <returns>null = it doesn't go back and forth</returns>
    public static PathEnds? Of(IReadOnlyList<TrackPoint> points)
    {
        var ends = Enumerable.Range(0, points.Count).Where(i =>
            Vector3.Distance(points[(i + points.Count - 1) % points.Count].Position, points[(i + 1) % points.Count].Position) <= SamePlace).ToList();
        return points.Count > 1 && ends.Count == 2 ? new PathEnds(ends[0], ends[1]) : null;
    }
}

/// <summary>Tells the followers which change their side from the ones which cross the way of the leader with every turn.</summary>
public static class SideChanges
{
    /// <summary>In yards: closer to the line of the leader it is on no side.</summary>
    private const float LeastLeft = 0.5f;
    /// <summary>In radians: the leader went back.</summary>
    private const float TurnsBack = 2.2f;
    /// <summary>A single one can be a corner which was cut.</summary>
    private const int EnoughChanges = 2;
    /// <summary>So many times as often it has to change at a turn as it does not, or changes somewhere else.</summary>
    private const int MuchMore = 3;

    /// <param name="walks">where the leader and the follower were at the same time, one after another. null = it is not known there</param>
    /// <returns>null = it doesn't change its side, or that can't be told</returns>
    public static SeenSide? Find(IReadOnlyList<SeenSide?> walks)
    {
        int changes = 0, stays = 0, others = 0;
        var sides = new List<SeenSide>();
        SeenSide? last = null;
        foreach (var seen in walks)
        {
            if (seen is not { } now)
            {
                last = null;
                continue;
            }
            if (MathF.Abs(now.Left) < LeastLeft)
                continue;
            sides.Add(now);
            if (last is { } before)
            {
                var isOtherSide = now.Left > 0 != before.Left > 0;
                var isBack = MathF.Abs(MathF.IEEERemainder(now.Heading - before.Heading, MathF.Tau)) >= TurnsBack;
                if (isBack && isOtherSide)
                    ++changes;
                else if (isBack)
                    ++stays;
                else if (isOtherSide)
                    ++others;
            }
            last = now;
        }
        if (changes < EnoughChanges || changes < MuchMore * Math.Max(stays, others))
            return null;
        sides.Sort((a, b) => MathF.Abs(a.Left).CompareTo(MathF.Abs(b.Left)));
        return sides[sides.Count / 2];
    }

    /// <summary>On which side the follower is while the leader comes to the first point.</summary>
    /// <param name="points">there and back</param>
    /// <param name="ends">of them</param>
    /// <param name="seen">where it was once</param>
    /// <returns>yards to the left, negative = to the right</returns>
    public static float LeftAtStart(IReadOnlyList<TrackPoint> points, PathEnds ends, SeenSide seen)
    {
        var (sin, cos) = MathF.SinCos(seen.Heading);
        var heading = new Vector3(cos, sin, 0);
        var leg = Enumerable.Range(0, points.Count).Where(i => Vector3.Dot(End(i) - points[i].Position, heading) > 0)
            .DefaultIfEmpty(points.Count - 1).MinBy(i => PatrolPathFinder.DistanceToSegment(seen.Position, points[i].Position, End(i)));
        var turns = (ends.First > leg ? 1 : 0) + (ends.Second > leg ? 1 : 0);
        return turns % 2 == 0 ? seen.Left : -seen.Left;

        Vector3 End(int i) => points[(i + 1) % points.Count].Position;
    }
}
