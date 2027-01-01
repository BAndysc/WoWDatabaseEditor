using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>
/// Finds the path a creature repeats. The server sends many splines per lap, with points added by its path finding, and
/// the player sees only parts of the walk. So the observations are compared by their shape, not by their points: every
/// track is resampled to equal distances, overlapping tracks are joined, then the walk is searched for a period (a loop)
/// or for a place where it turns back.
/// </summary>
public static partial class PatrolPathFinder
{
    /// <summary>Two passes over the same place differ by at most this many yards.</summary>
    private const float Tolerance = 2.5f;
    private const float MinTolerance = 0.75f;
    /// <summary>An area that many times as wide as the tolerance is small.</summary>
    private const float AreaPerTolerance = 15;
    private const float MinLoopYards = 20;
    /// <summary>Less is no part of a path.</summary>
    private const float MinPartYards = 8;
    private const float MinOverlap = 12;
    private const float MinExtent = 5;
    /// <summary>The diameter of usual random movement.</summary>
    private const float WanderExtent = 40;
    internal const float MaxGap = 4;
    /// <summary>Pauses up to this are network delay between splines.</summary>
    private const uint MinWaitMs = 800;
    /// <summary>Longer pauses are something else: a scene, a conversation, the player being far away.</summary>
    private const uint MaxWaitMs = 5 * 60 * Amounts.MsPerSecond;
    /// <summary>A shorter movement tells nothing of a path.</summary>
    private const float MinTrackYards = 3;
    /// <summary>A shorter lap can't be told from the spread of the points.</summary>
    private const float MinLapYards = 8;
    /// <summary>So far the way back has to be the same as the way there.</summary>
    private const float MinMirroredYards = 6;
    /// <summary>So far beside its path a unit can come to it.</summary>
    private const float ApproachTolerance = 7;
    /// <summary>Part of a lap which has to repeat, and which two laps can differ by.</summary>
    private const float MinRepeatedPart = 0.2f, MaxLapDifference = 0.1f;
    /// <summary>Parts of the seen movement which are on the path.</summary>
    private const float GoodFit = 0.9f, PoorFit = 0.75f;
    /// <summary>Laps to be sure, and to have seen the whole path nearly once. In a small area it needs more of them.</summary>
    private const float ManyLaps = 1.5f, OneLap = 0.9f, ManySmallLaps = 3, FewSmallLaps = 2;
    /// <summary>No path of a database was seen with more, unless the unit walked it again and again.</summary>
    internal const float UnclearRandomRatio = 0.45f;
    /// <summary>Who wanders seldom has more room.</summary>
    private const float WanderYards = 30;
    private const float SimplifyTolerance = 0.5f;
    private const int MaxSamples = 6000;
    private const int MaxTracks = 60;

    /// <param name="Fit">which part of everything seen is on the path</param>
    /// <param name="Laps">how many laps that is</param>
    private readonly record struct Evidence(float Fit, float Laps)
    {
        /// <summary>The server sent it as a whole.</summary>
        public static Evidence OfServer => new(1, ManySmallLaps);
    }

    /// <summary>The walk is mirrored around it.</summary>
    /// <param name="Index">of the sample</param>
    /// <param name="Matched">number of mirrored samples on each side</param>
    private readonly record struct Turn(int Index, int Matched);

    private sealed record FoundLap(PatrolShape Shape, ExtractionConfidence Confidence, List<TrackPoint> Points, string Reason)
    {
        /// <summary>The way from the only end which was seen, null = both were, or none.</summary>
        public List<TrackPoint>? Half { get; init; }
    }

    /// <summary>A unit which wanders around walks there and back by chance too, but then goes somewhere else.</summary>
    private static ExtractionConfidence LimitOf(PatrolShape shape, Evidence evidence, float extent)
    {
        if (shape == PatrolShape.Partial || evidence.Fit < PoorFit)
            return ExtractionConfidence.Low;
        // random movement stays in a small area
        bool isSmall = extent < WanderExtent;
        if (evidence.Fit >= GoodFit && evidence.Laps >= (isSmall ? ManySmallLaps : ManyLaps))
            return ExtractionConfidence.High;
        return evidence.Laps >= (isSmall ? FewSmallLaps : OneLap) ? ExtractionConfidence.Medium : ExtractionConfidence.Low;
    }

    private static Evidence EvidenceOf(List<TrackPoint> lap, PatrolShape shape, float length, List<Observation> observations)
    {
        if (observations.Any(o => o.Track.IsCyclic))
            return Evidence.OfServer;
        var closed = shape == PatrolShape.Partial ? lap : lap.Append(lap[0]).ToList();
        // in a small area a wide path would cover everything
        var tolerance = Math.Clamp(Extent(lap.Select(p => p.Position).ToArray()) / AreaPerTolerance, MinTolerance, Tolerance);
        float seen = 0, onPath = 0;
        var path = new PathProximity(closed, tolerance);
        foreach (var observation in observations)
        {
            var matched = 0;
            foreach (var sample in observation.Samples)
                if (path.Contains(sample))
                    ++matched;
            seen += observation.Length;
            onPath += observation.Length * matched / observation.Samples.Length;
        }
        return new Evidence(seen > 0 ? onPath / seen : 0, length > 0 ? onPath / length : 0);
    }

    /// <summary>A lap in a small area which is so many times as long as the area is wide goes criss-cross: the unit only shuffles about.</summary>
    private const float MaxWindings = 6;

    internal static bool IsShuffling(PatrolPath path) =>
        Extent(path.Points.Select(p => p.Position).ToArray()) is < MinLoopYards and var extent && path.Length > extent * MaxWindings;

    /// <summary>Who turns round so often without going back the same way goes somewhere at random.</summary>
    private const int ManySharpTurns = 2;
    /// <summary>The cosine of the angle between the way before and after a point: it goes more back than forth.</summary>
    private const float SharpTurn = -0.5f;

    /// <summary>A single way seen once which turns round again and again: the path finding of the server around obstacles, or random moves.</summary>
    internal static bool IsZigzag(PatrolPath path)
    {
        if (path.Shape != PatrolShape.Partial)
            return false;
        int turns = 0;
        for (int i = 1; i + 1 < path.Points.Count; ++i)
        {
            var (before, after) = (path.Points[i].Position - path.Points[i - 1].Position, path.Points[i + 1].Position - path.Points[i].Position);
            if (before.LengthSquared() > 0 && after.LengthSquared() > 0 && Vector3.Dot(Vector3.Normalize(before), Vector3.Normalize(after)) < SharpTurn)
                ++turns;
        }
        return turns >= ManySharpTurns;
    }

    /// <param name="units">the same creature, once for each time it was in sight</param>
    public static PatrolPath? Find(IReadOnlyCollection<SniffedObject> units) => units.Count == 0 ? null : Find([.. units.SelectMany(u => u.Tracks)], units.Max(u => u.RandomRatio));

    /// <summary>The path walked in these observations, or null when the unit hardly moved. Observations of several
    /// sniffs, or of several lives of one spawn, can be given together.</summary>
    /// <param name="observations">of the unit</param>
    /// <param name="randomRatio">1 = it moves randomly for sure, 0 = it does not</param>
    /// <param name="onlyWhole">parts of a path are of no use: much faster when there are many</param>
    public static PatrolPath? Find(IReadOnlyList<MovementTrack> observations, float randomRatio = 0, bool onlyWhole = false)
    {
        var tracks = observations.Where(t => t.Points.Count >= 2 && t.Length >= MinTrackYards).ToList();
        if (tracks.Count == 0)
            return null;

        var speeds = tracks.Where(t => t.MoveSeconds > 1).Select(t => t.Length / t.MoveSeconds).Order().ToList();
        var speed = speeds.Count > 0 ? speeds[speeds.Count / 2] : 0;

        var observed = tracks.ConvertAll(t => new Observation(t));
        PatrolPath Result(PatrolShape shape, ExtractionConfidence confidence, List<TrackPoint> lap, string reason, MovementTrack? cyclic = null, bool hasUnseenEnd = false, bool hasOwnStops = false)
        {
            // (each point of a closed spline bends the curve: none is left out)
            if (cyclic == null)
                lap = hasOwnStops ? WithOwnStops(lap, tracks) : Finalize(lap, shape, observed);
            var length = LengthOf(lap) + (shape == PatrolShape.Partial ? 0 : Vector3.Distance(lap[0].Position, lap[^1].Position));
            var evidence = EvidenceOf(lap, shape, length, observed);
            var limit = LimitOf(shape, evidence, Extent(lap.Select(p => p.Position).ToArray()));
            var canWander = cyclic == null && randomRatio > UnclearRandomRatio && !(evidence.Fit >= GoodFit && evidence.Laps >= FewSmallLaps);
            if (canWander)
                limit = ExtractionConfidence.Low;
            return new PatrolPath
            {
                IsWandering = canWander && Extent(lap.Select(p => p.Position).ToArray()) <= WanderYards,
                HasUnseenEnd = hasUnseenEnd,
                Shape = shape, Confidence = confidence < limit ? confidence : limit, Points = lap, Length = length,
                Laps = cyclic == null ? evidence.Laps : null, Share = cyclic == null ? (int)MathF.Round(evidence.Fit * 100) : null, IsCyclic = cyclic != null, Flies = cyclic is { Flies: true }, IsSmooth = cyclic != null || tracks.Sum(t => t.Curves) > tracks.Sum(t => t.Lines), Speed = cyclic is { MoveSeconds: > 0 } ? length / cyclic.MoveSeconds : speed,
                Reason = cyclic != null ? reason : $"{reason}; {evidence.Fit * 100:0}% of the seen movement is on this path, {evidence.Laps:0.0} laps walked" + (canWander ? ". It turned to ever new places: it can wander around as well" : "")
            };
        }

        if (tracks.Where(t => t.IsCyclic).MaxBy(t => t.Length) is { } cyclic)
            return Result(PatrolShape.Loop, ExtractionConfidence.High, cyclic.Points, "the server sent the whole path at once, as a closed spline", cyclic);

        PatrolPath? best = null;
        var halves = new List<List<TrackPoint>>();
        foreach (var points in Join(tracks))
        {
            var length = LengthOf(points);
            var walk = Walk.Create(points, Math.Max(1, length / MaxSamples));
            if (Extent(walk.Samples) < MinExtent)
                continue;
            if (FindLap(walk) is not { } found || onlyWhole && found.Shape == PatrolShape.Partial)
                continue;
            if (found.Half is { } half)
                halves.Add(half);
            Consider(found);
        }
        foreach (var whole in JoinHalves(halves))
            Consider(whole);
        return best is { Shape: not PatrolShape.Partial } || FindRoundOfStops(tracks) is not { } round ? best : Result(round.Shape, round.Confidence, round.Points, round.Reason, hasOwnStops: true);

        void Consider(FoundLap found)
        {
            var path = Result(found.Shape, found.Confidence, found.Points, found.Reason, hasUnseenEnd: found.Half != null);
            // (one which can't get to its goal is set back again and again)
            if (path.Points.Count >= 2 && Extent([.. path.Points.Select(p => p.Position)]) >= MinExtent && !IsShuffling(path) && (best == null || path.Confidence > best.Confidence ||
                                          path.Confidence == best.Confidence && path.Length > best.Length))
                best = path;
        }
    }

    private static FoundLap? FindLap(Walk walk)
    {
        var samples = walk.Samples;
        var step = walk.Step;
        int n = samples.Length;

        // 1. a period: everything from some moment on is the same as one lap earlier
        int minLag = (int)MathF.Ceiling(MinLapYards / step);
        for (int lag = minLag; lag < n - (int)(MinOverlap / step); ++lag)
        {
            int matched = 0;
            for (int t = n - lag - 1; t >= 0 && Near(samples[t], samples[t + lag]); --t)
                ++matched;
            var from = n - lag - matched;
            // (a loop seen in parts closes when the last part goes along the beginning of the first one: that is enough of a long lap)
            if (matched * step < (from == 0 ? MinOverlap : Math.Max(MinOverlap, MinRepeatedPart * lag * step)))
                continue;
            // (several laps which are not close enough to each other to see the period)
            if (matched < (ManyLaps - 1) * lag && GoesOverItself(samples.AsSpan(from, lag), step))
                continue;
            // a unit standing in a small circle has every period
            if (Extent(samples.AsSpan(from, lag)) < MinExtent)
                continue;
            var laps = 1 + matched / (float)lag;
            var lap = walk.Cut(from * step, Math.Min((from + lag) * step, walk.Length));
            var confidence = laps >= ManyLaps ? ExtractionConfidence.High : ExtractionConfidence.Medium;
            var turns = FindTurns(Walk.Create(lap, step).Samples, step);
            // going there and back is a loop with a period too: write it from one end to the other
            if (AsBackAndForth(walk, lag * step) is { } between)
                return new FoundLap(PatrolShape.BackAndForth, ExtractionConfidence.High, between, $"back and forth, seen {laps:0.0} times");
            return new FoundLap(PatrolShape.Loop, confidence, lap, $"loop, seen {laps:0.0} times" + (turns.Count > 0 ? $", with {turns.Count} turn(s) back" : ""));
        }

        // 2. places where the unit turned and went back the same way
        if (AsBackAndForth(walk, null) is { } ends)
            return new FoundLap(PatrolShape.BackAndForth, ExtractionConfidence.High, ends, "back and forth, both ends seen");
        var turn = FindTurns(samples, step).Where(t => ReachesEnd(t, n, step)).OrderByDescending(t => t.Matched).FirstOrDefault();
        if (turn.Matched > 0)
        {
            var isStart = turn.Index >= n - 1 - turn.Index;
            var seen = isStart ? samples.AsSpan(0, turn.Index + 1).ToArray() : samples.AsSpan(turn.Index).ToArray().Reverse().ToArray();
            var approach = LengthOfApproach(seen, step);
            var end = walk.DistanceOfTurn(turn.Index);
            var there = isStart ? walk.Cut(approach, end) : walk.Cut(end, walk.Length - approach);
            List<TrackPoint> half = [.. there];
            if (isStart)
                half.Reverse();
            if (approach > 0)
                return new FoundLap(PatrolShape.BackAndForth, ExtractionConfidence.Medium, there, "back and forth, one of the ends seen once") { Half = half };
            return new FoundLap(PatrolShape.BackAndForth, ExtractionConfidence.Medium, there, "back and forth, only one end seen - the path can be longer") { Half = half };
        }

        // 3. it came back to where it was first seen
        if (walk.Length >= MinLoopYards && Near(samples[0], samples[^1]))
            return new FoundLap(PatrolShape.Loop, ExtractionConfidence.Medium, walk.Cut(0, walk.Length), "loop, seen once");

        return walk.Length >= MinPartYards
            ? new FoundLap(PatrolShape.Partial, ExtractionConfidence.Low, walk.Cut(0, walk.Length), "only a part was seen: the unit was not seen coming back")
            : null;
    }

    /// <summary>Most of the way was gone at another time as well, to the same side.</summary>
    private static bool GoesOverItself(ReadOnlySpan<Vector3> samples, float step)
    {
        var apart = (int)(MinOverlap / step);
        var ahead = Math.Max(1, apart / 2);
        var again = 0;
        for (int i = 0; i < samples.Length; ++i)
            for (int j = 0; j < samples.Length; ++j)
                if (Math.Abs(i - j) > apart && samples.Length - Math.Abs(i - j) > apart && Near(samples[i], samples[j])
                    && Near(samples[(i + ahead) % samples.Length], samples[(j + ahead) % samples.Length]))
                {
                    ++again;
                    break;
                }
        return again * 2 > samples.Length;
    }

    /// <summary>A unit comes to its path from beside it, e.g. after a fight, walks to the end of the path and turns: until there it is not
    /// yet a part of the way back. 0 = it was on the path from the beginning.</summary>
    private static float LengthOfApproach(Vector3[] samples, float step)
    {
        for (int turn = (samples.Length - 1) / 2; turn * step >= MinMirroredYards; --turn)
        {
            int k = 1;
            while (k <= turn && Vector3.Distance(samples[turn - k], samples[turn + k]) <= ApproachTolerance)
                ++k;
            if (k > turn)
                return turn * step;
        }
        return 0;
    }

    private static bool ReachesEnd(Turn turn, int n, float step) =>
        turn.Matched >= Math.Min(turn.Index, n - 1 - turn.Index) - (int)MathF.Ceiling(Tolerance / step);

    /// <summary>The way between two turns when the unit does nothing but go between them.</summary>
    private static List<TrackPoint>? AsBackAndForth(Walk walk, float? period)
    {
        var turns = FindTurns(walk.Samples, walk.Step);
        List<TrackPoint>? best = null;
        float bestLength = 0;
        for (int i = 1; i < turns.Count; ++i)
        {
            var length = (turns[i].Index - turns[i - 1].Index) * walk.Step;
            // the way back was the same as the way there, on both sides or up to the end of the observation
            bool Mirrored(Turn t) => t.Matched * walk.Step >= length - 2 * Tolerance ||
                                                         ReachesEnd(t, walk.Samples.Length, walk.Step);
            if (!Mirrored(turns[i]) || !Mirrored(turns[i - 1]))
                continue;
            if (period.HasValue && Math.Abs(period.Value - 2 * length) > Math.Max(3 * Tolerance, MaxLapDifference * period.Value))
                continue;
            if (length > bestLength)
            {
                best = walk.Cut(walk.DistanceOfTurn(turns[i - 1].Index), walk.DistanceOfTurn(turns[i].Index));
                bestLength = length;
            }
        }
        return best;
    }

    private static List<Turn> FindTurns(Vector3[] samples, float step)
    {
        var candidates = new List<Turn>();
        int n = samples.Length;
        for (int d = 1; d < n - 1; ++d)
        {
            int k = 0;
            while (d - k - 1 >= 0 && d + k + 1 < n && Near(samples[d - k - 1], samples[d + k + 1]))
                ++k;
            if (k * step < MinMirroredYards)
                continue;
            candidates.Add(new Turn(d, k));
        }

        var turns = new List<Turn>();
        // the samples next to a turn are mirrored for some yards too: the best one of the neighbourhood counts
        foreach (var candidate in candidates.OrderByDescending(c => c.Matched))
            if (turns.All(t => Math.Abs(t.Index - candidate.Index) * step > 2 * Tolerance))
                turns.Add(candidate);
        turns.Sort((a, b) => a.Index.CompareTo(b.Index));
        return turns;
    }

    private static float Extent(ReadOnlySpan<Vector3> samples)
    {
        var min = samples[0];
        var max = samples[0];
        foreach (var sample in samples)
        {
            min = Vector3.Min(min, sample);
            max = Vector3.Max(max, sample);
        }
        return Vector3.Distance(min, max);
    }
}
