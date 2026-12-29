using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Extraction.Formations;

/// <summary>Where one walks around another.</summary>
/// <param name="Ahead">yards in front, negative = behind</param>
/// <param name="Left">yards to the left, negative = to the right</param>
public readonly record struct FormationOffset(float Ahead, float Left)
{
    public float Yards => MathF.Sqrt(Ahead * Ahead + Left * Left);
    /// <summary>In radians counterclockwise from where the leader looks.</summary>
    public float Angle => MathF.Atan2(Left, Ahead);

    public static FormationOffset operator +(FormationOffset a, FormationOffset b) => new(a.Ahead + b.Ahead, a.Left + b.Left);
    public static FormationOffset operator -(FormationOffset a, FormationOffset b) => new(a.Ahead - b.Ahead, a.Left - b.Left);
}

/// <summary>Two walk together.</summary>
/// <param name="Unit">the one</param>
/// <param name="Other">the one which is always at the same place around it</param>
/// <param name="Offset">where</param>
/// <param name="Fit">the part of the way on which it was there</param>
/// <param name="Yards">how far they were seen walking together</param>
public readonly record struct WalkingPair(uint Unit, uint Other, FormationOffset Offset, float Fit, float Yards)
{
    private const float SureFit = 0.65f;
    /// <summary>Two can go the same way for a while without being a group.</summary>
    private const float SureYards = 60;

    /// <summary>How much it tells.</summary>
    public float Weight => Fit * Yards;
    /// <summary>False = it was seen for a short time, or it was not always there: enough only for one more of a group.</summary>
    public bool IsSure => Fit >= SureFit && Yards >= SureYards;
}

/// <param name="Unit">which follows</param>
/// <param name="Offset">where it walks around the leader</param>
/// <param name="Side">null = it does not change its side</param>
public readonly record struct Follower(uint Unit, FormationOffset Offset, SeenSide? Side = null);

/// <param name="Leader">walks in front</param>
/// <param name="Followers">the closest first</param>
/// <param name="Fit">of the worst sure pair</param>
/// <param name="Yards">how far they were seen, the shortest way of a pair</param>
public sealed record WalkingGroup(uint Leader, IReadOnlyList<Follower> Followers, float Fit, float Yards);

/// <summary>Finds creatures which walk together.</summary>
public static class FormationFinder
{
    /// <summary>They are no group when they are further from each other.</summary>
    private const float MaxDistance = 15;
    /// <summary>Two on the same place run the same way, e.g. in a script. They are no formation.</summary>
    internal const float LeastDistance = 0.75f;
    /// <summary>A follower cuts the corners of the way, so it is not always at its place.</summary>
    private const float PlaceTolerance = 3;
    /// <summary>Two which stay around one place are always close to their places by chance.</summary>
    private const float LeastWidth = 5 * PlaceTolerance;
    private const float LeastFit = 0.5f, LeastYards = 30;
    private const int LeastSamples = 8;
    /// <summary>Between two samples; more is a jump to another place.</summary>
    private const float MaxStepYards = 15;
    /// <summary>The followers turn a bit later than the leader.</summary>
    private const double TurnSeconds = 1.5;
    /// <summary>The ones which are so little behind the first one can be the leader as well.</summary>
    private const float SameRowYards = 0.75f;

    /// <param name="Id">what the result calls it</param>
    /// <param name="Walk">where it was</param>
    public readonly record struct Unit(uint Id, WalkTimeline Walk);

    /// <summary>Finds which of the units keep their places around each other.</summary>
    /// <param name="units">of one sniff and one map</param>
    /// <param name="output">gets a pair for each direction in which it can be told</param>
    public static void FindPairs(IReadOnlyList<Unit> units, List<WalkingPair> output)
    {
        var samples = new List<WalkTimeline.Sample>();
        var walkers = units.Where(u => !u.Walk.IsEmpty && u.Walk.Bounds.Width >= LeastWidth).ToList();
        foreach (var (id, walk) in walkers)
        {
            walk.SampleWalks(samples, TurnSeconds);
            foreach (var (otherId, other) in walkers)
                if (otherId != id && other.From < walk.To && other.To > walk.From
                    && other.Bounds.CanBeWithin(MaxDistance, walk.Bounds) && PairOf(id, samples, otherId, other) is { } pair)
                    output.Add(pair);
        }
    }

    /// <summary>Puts the pairs together.</summary>
    /// <param name="pairs">the same pair can be there several times</param>
    /// <param name="hasPath">whether it is known already that the unit walks a path of its own: the others follow it</param>
    public static List<WalkingGroup> Group(IReadOnlyList<WalkingPair> pairs, Func<uint, bool> hasPath)
    {
        var best = pairs.GroupBy(p => (p.Unit, p.Other)).Select(same => same.MaxBy(p => p.Weight)).ToLookup(p => p.Unit);
        var backwards = best.SelectMany(p => p).ToLookup(p => p.Other);
        var result = new List<WalkingGroup>();
        var taken = new HashSet<uint>();
        foreach (var first in best.Where(p => p.Any(pair => pair.IsSure)).OrderByDescending(p => p.Count(pair => pair.IsSure)).ThenByDescending(p => p.Sum(pair => pair.Weight)))
        {
            if (!taken.Add(first.Key))
                continue;
            var places = new Dictionary<uint, FormationOffset> { [first.Key] = default };
            var open = new Queue<uint>([first.Key]);
            float fit = 1, yards = float.MaxValue;
            while (open.TryDequeue(out var unit))
            {
                foreach (var pair in best[unit].OrderByDescending(p => p.Weight))
                    Place(pair, pair.Other, places[unit] + pair.Offset);
                foreach (var pair in backwards[unit].OrderByDescending(p => p.Weight))
                    Place(pair, pair.Unit, places[unit] - pair.Offset);
            }
            if (places.Count > 1)
                result.Add(ToGroup(places, fit, yards, hasPath));

            void Place(WalkingPair pair, uint unit, FormationOffset place)
            {
                if (!taken.Add(unit))
                    return;
                places[unit] = place;
                open.Enqueue(unit);
                if (pair.IsSure)
                    (fit, yards) = (MathF.Min(fit, pair.Fit), MathF.Min(yards, pair.Yards));
            }
        }
        return result;
    }

    private static WalkingGroup ToGroup(Dictionary<uint, FormationOffset> places, float fit, float yards, Func<uint, bool> hasPath)
    {
        var withPath = places.Keys.Where(hasPath).ToList();
        var leader = withPath.Count == 1 ? withPath[0] : FirstOf(places);
        var from = places[leader];
        return new WalkingGroup(leader, [.. places.Where(p => p.Key != leader).Select(p => new Follower(p.Key, p.Value - from)).OrderBy(f => f.Offset.Yards)], fit, yards);
    }

    /// <summary>The one in front of the others. In a row it is the one in the middle, and of two the right one.</summary>
    private static uint FirstOf(Dictionary<uint, FormationOffset> places)
    {
        var front = places.Values.Max(p => p.Ahead);
        var middle = places.Values.Average(p => p.Left);
        return places.Where(p => p.Value.Ahead >= front - SameRowYards)
            .OrderBy(p => MathF.Round(MathF.Abs(p.Value.Left - middle))).ThenBy(p => p.Value.Left).First().Key;
    }

    /// <summary>Looks how a follower goes when its leader turns back.</summary>
    /// <param name="walks">of the two, seen at the same time</param>
    /// <returns>null = it stays on the same side of the leader</returns>
    public static SeenSide? SideOf(IEnumerable<(WalkTimeline Leader, WalkTimeline Follower)> walks)
    {
        var seen = new List<SeenSide?>();
        var samples = new List<WalkTimeline.Sample>();
        foreach (var (leader, follower) in walks)
        {
            leader.SampleWalks(samples, TurnSeconds);
            foreach (var sample in samples)
                seen.Add(follower.PositionAt(sample.Seconds) is { } position && Vector3.Distance(position, sample.Position) <= MaxDistance
                    ? new SeenSide(sample.Position, sample.Heading, OffsetOf(sample, position).Left) : null);
            seen.Add(null);
        }
        return SideChanges.Find(seen);
    }

    private static FormationOffset OffsetOf(WalkTimeline.Sample leader, Vector3 position)
    {
        var offset = position - leader.Position;
        var (sin, cos) = MathF.SinCos(leader.Heading);
        return new FormationOffset(offset.X * cos + offset.Y * sin, offset.Y * cos - offset.X * sin);
    }

    /// <returns>null = they do not walk together</returns>
    private static WalkingPair? PairOf(uint id, List<WalkTimeline.Sample> samples, uint otherId, WalkTimeline other)
    {
        List<float>? ahead = null, left = null;
        float yards = 0;
        Vector3? last = null;
        foreach (var sample in samples)
        {
            if (other.PositionAt(sample.Seconds) is not { } position)
            {
                last = null;
                continue;
            }
            var offset = OffsetOf(sample, position);
            (ahead ??= []).Add(offset.Ahead);
            (left ??= []).Add(offset.Left);
            if (last is { } before && Vector3.Distance(before, sample.Position) is var step and < MaxStepYards)
                yards += step;
            last = sample.Position;
        }
        if (ahead == null || left == null || ahead.Count < LeastSamples || yards < LeastYards)
            return null;
        var usual = new FormationOffset(Median(ahead), Median(left));
        if (usual.Yards is < LeastDistance or > MaxDistance)
            return null;
        int there = 0;
        for (int i = 0; i < ahead.Count; ++i)
            if ((new FormationOffset(ahead[i], left[i]) - usual).Yards <= PlaceTolerance)
                ++there;
        var fit = there / (float)ahead.Count;
        return fit >= LeastFit ? new WalkingPair(id, otherId, usual, fit, yards) : null;
    }

    private static float Median(List<float> values)
    {
        var sorted = values.ToArray();
        Array.Sort(sorted);
        return sorted[sorted.Length / 2];
    }
}
