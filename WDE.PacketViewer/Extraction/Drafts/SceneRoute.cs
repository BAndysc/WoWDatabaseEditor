using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A place away from the way of a creature.</summary>
/// <param name="Place">on the way of the script</param>
/// <param name="Yards">from where it went</param>
public readonly record struct Detour(ScenePosition Place, float Yards);

/// <summary>A move which goes around: a script which only knows its end would take the straight way.</summary>
/// <param name="From">where the move starts</param>
/// <param name="Points">where it goes through, with the end</param>
/// <param name="Deviation">how far the way is from the straight line, in yards</param>
/// <param name="Speed">yards in a second, 0 = the sniff doesn't tell</param>
/// <param name="IsSmooth">it flies or goes in a curve</param>
public sealed record SceneRoute(ScenePosition From, IReadOnlyList<ScenePosition> Points, float Deviation, float Speed, bool IsSmooth)
{
    /// <summary>On the ground the server finds the way around obstacles itself.</summary>
    private const float MinDeviation = 10, MinSmoothDeviation = 3;
    /// <summary>A point so close to the way without it is left out.</summary>
    private const float SamePlaceYards = 0.5f;
    private const float SampleYards = 2;
    private const int MaxSamples = 500;

    /// <summary>It goes at another speed than the creature usually does.</summary>
    public bool HasOwnSpeed { get; init; }

    /// <summary>What a path has to tell, null = the creature goes at its usual speed</summary>
    public float? PathSpeed => (IsSmooth || HasOwnSpeed) && Speed > 0 ? MathF.Round(Speed, SpeedDecimals) : null;

    private const int SpeedDecimals = 2;

    /// <summary>For the end of a note about a path which the core can fly in one curve.</summary>
    public string WhatACurveNeeds => IsSmooth ? ". It goes there in curves: the server does that only when the creature template lets it fly, else it goes straight from point to point" : "";

    /// <summary>With the speed, when the creature would take another time for the way.</summary>
    /// <param name="template">of the creature</param>
    /// <param name="isRunning">or it walks</param>
    public SceneRoute For(ICreatureTemplate? template, bool isRunning) =>
        Speed > 0 && PathTravel.TimeOf(Speed, isRunning, template) is var second && (second.Min > Amounts.MsPerSecond || second.Max < Amounts.MsPerSecond) ? this with { HasOwnSpeed = true } : this;

    /// <returns>null = it goes straight, or nearly so</returns>
    public static SceneRoute? Of(SniffEvent move) =>
        WayOf(move) is { } way && way.Deviation >= (way.IsSmooth ? MinSmoothDeviation : MinDeviation) ? way : null;

    /// <summary>Also of a move which goes straight.</summary>
    /// <returns>null = the sniff doesn't tell it</returns>
    public static SceneRoute? WayOf(SniffEvent move)
    {
        if (move.Points is not { Count: > 0 } points || ScenePosition.Of(move.From) is not { } from)
            return null;
        var way = points.Select(p => new ScenePosition(p[0], p[1], p[2])).ToList();
        return new SceneRoute(from, Simplify(from, way), way.Max(p => p.DistanceTo(from, way[^1])), SpeedOf(move), move.Smooth == true);
    }

    /// <summary>From where the move begins to where it ends, on the ground. null = the sniff doesn't tell it.</summary>
    public static float? YardsOf(SniffEvent move) => move is { From: { } from, Position: { } to } ? MathF.Sqrt((to[0] - from[0]) * (to[0] - from[0]) + (to[1] - from[1]) * (to[1] - from[1])) : null;

    /// <summary>Longer walks of scripts go to a place.</summary>
    private const float FarthestAhead = 20;
    /// <summary>The walk has nearly the direction of the facing, in radians, and its length is nearly a number without decimals, in yards.</summary>
    private const float SameDirection = 0.1f, WholeYards = 0.1f;

    /// <summary>In yards: what rises less only goes over the ground, and what goes farther to the side goes somewhere.</summary>
    private const float LeastRise = 3, StraightUp = 0.5f;

    /// <summary>A script made it go some yards to where it looked, or straight up.</summary>
    /// <param name="move">of the creature</param>
    /// <param name="mover">the facing is only known until it moves for the first time</param>
    /// <returns>null = it went to a place</returns>
    public static RelativeMove? RelativeMoveOf(SniffEvent move, SniffObjectInfo? mover)
    {
        if (move is not { From: { } from, Position: { } to } || YardsOf(move) is not { } yards)
            return null;
        if (yards <= StraightUp)
            return RiseOf(move) is >= LeastRise and var rise && IsWhole(rise) ? new RelativeMove(MathF.Round(rise), RelativeDirection.Up) : null;
        if (yards is < 1 or > FarthestAhead || !IsWhole(yards) || mover?.FirstOrientation is not { } facing || ScenePosition.Of(mover.FirstPosition)?.DistanceTo(ScenePosition.Of(from)!.Value) is not <= SamePlaceYards)
            return null;
        return MathF.Abs(MathF.IEEERemainder(MathF.Atan2(to[1] - from[1], to[0] - from[0]) - facing, MathF.Tau)) <= SameDirection ? new RelativeMove(MathF.Round(yards), RelativeDirection.Ahead) : null;
    }

    /// <summary>In yards: who only comes near stops farther away.</summary>
    private const float SamePoint = 0.1f, LeastWalk = 1;

    /// <summary>A script sent it to the player: it goes to the very point where the client told that the player stands.</summary>
    /// <param name="move">of the creature</param>
    /// <param name="player">where the player is, null = not known</param>
    public static bool EndsAtPlayer(SniffEvent move, PlayerTrack? player) =>
        YardsOf(move) is >= LeastWalk && player?.PlaceAt(move.TimeMs) is { } stands && move.Position is { } to
        && MathF.Abs(stands.X - to[0]) <= SamePoint && MathF.Abs(stands.Y - to[1]) <= SamePoint;

    private static bool IsWhole(float yards) => MathF.Abs(yards - MathF.Round(yards)) <= WholeYards;

    /// <summary>How much higher a move ends, in yards. null = the sniff doesn't tell it.</summary>
    public static float? RiseOf(SniffEvent move) => move is { From: { } from, Position: { } to } ? to[2] - from[2] : null;

    /// <summary>In yards per second, 0 = the sniff doesn't tell.</summary>
    public static float SpeedOf(SniffEvent move)
    {
        if (move.Points is not { Count: > 0 } points || move.DurationMs is not > 0)
            return 0;
        var last = ScenePosition.Of(move.From ?? points[0])!.Value;
        float length = 0;
        foreach (var point in points)
        {
            var next = new ScenePosition(point[0], point[1], point[2]);
            length += last.DistanceTo(next);
            last = next;
        }
        return length / ((move.DurationMs.Value - (move.PausesMs ?? 0)) / 1000f);
    }

    /// <summary>How far the two are from each other when both are followed at the same time, each at its own speed and never
    /// back. This one can be a part of the other.</summary>
    public float DistanceFrom(IReadOnlyList<ScenePosition> route)
    {
        var (way, other) = (Sample(Points), Sample(route));
        // the shortest leash with which one can come to each place of the other, for the last place of the way
        var leash = new float[other.Count];
        for (int i = 0; i < other.Count; ++i)
            leash[i] = way[0].DistanceTo(other[i]);
        foreach (var place in way.Skip(1))
        {
            var before = leash[0];
            leash[0] = Math.Max(before, place.DistanceTo(other[0]));
            for (int i = 1; i < leash.Length; ++i)
            {
                var shortest = Math.Min(Math.Min(before, leash[i]), leash[i - 1]);
                before = leash[i];
                leash[i] = Math.Max(shortest, place.DistanceTo(other[i]));
            }
        }
        return leash.Min();
    }

    /// <summary>The place of a scripted way which is the farthest one from where the creature went.</summary>
    /// <param name="scripted">the way of the script</param>
    /// <param name="seen">where it went</param>
    /// <param name="isSeenToTheEnd">it can't have gone on after what was seen</param>
    public static Detour FindDetour(IReadOnlyList<ScenePosition> scripted, IReadOnlyList<ScenePosition> seen, bool isSeenToTheEnd)
    {
        var places = Sample(scripted);
        int first = 0, last = 0;
        for (int i = 1; i < places.Count; ++i)
        {
            if (places[i].DistanceTo(seen[0]) < places[first].DistanceTo(seen[0]))
                first = i;
            if (places[i].DistanceTo(seen[^1]) <= places[last].DistanceTo(seen[^1]))
                last = i;
        }
        var farthest = new Detour(seen[0], 0);
        for (int i = first; i <= (isSeenToTheEnd ? places.Count - 1 : last); ++i)
        {
            var away = seen.Count == 1 ? places[i].DistanceTo(seen[0]) : float.MaxValue;
            for (int j = 1; j < seen.Count; ++j)
                away = Math.Min(away, places[i].DistanceTo(seen[j - 1], seen[j]));
            if (away > farthest.Yards)
                farthest = new Detour(places[i], away);
        }
        return farthest;
    }

    /// <summary>Places on the way, close to each other.</summary>
    private static List<ScenePosition> Sample(IReadOnlyList<ScenePosition> way)
    {
        float length = 0;
        for (int i = 1; i < way.Count; ++i)
            length += way[i - 1].DistanceTo(way[i]);
        var step = Math.Max(SampleYards, length / MaxSamples);
        var places = new List<ScenePosition> { way[0] };
        for (int i = 1; i < way.Count; ++i)
        {
            var (from, to) = (way[i - 1], way[i]);
            var parts = Math.Max(1, (int)MathF.Ceiling(from.DistanceTo(to) / step));
            for (int part = 1; part <= parts; ++part)
                places.Add(from.Towards(to, (float)part / parts));
        }
        return places;
    }

    /// <summary>Without the points on the straight lines between the others.</summary>
    private static List<ScenePosition> Simplify(ScenePosition from, IReadOnlyList<ScenePosition> way)
    {
        var result = new List<ScenePosition>();
        var parts = new Stack<(int First, int Last)>();
        ScenePosition At(int index) => index < 0 ? from : way[index];
        parts.Push((-1, way.Count - 1));
        while (parts.TryPop(out var part))
        {
            var (farthest, distance) = (-1, SamePlaceYards);
            for (int i = part.First + 1; i < part.Last; ++i)
                if (way[i].DistanceTo(At(part.First), At(part.Last)) is var away && away > distance)
                    (farthest, distance) = (i, away);
            if (farthest == -1)
                result.Add(way[part.Last]);
            else
            {
                parts.Push((farthest, part.Last));
                parts.Push((part.First, farthest));
            }
        }
        return result;
    }
}
