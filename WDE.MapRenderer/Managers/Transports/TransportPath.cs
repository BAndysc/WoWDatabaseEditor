using System.Numerics;
using WDE.MpqReader.DBC;

namespace WDE.MapRenderer.Managers.Transports;

/// <summary>Where a transport which follows a path of the client (a ship, a zeppelin) is at a time of its round.
/// The path is made of pieces, one for each map it crosses or each jump it makes. The first and the last place of
/// a piece only give the curve its direction: the transport appears at the second place and is gone at the one
/// before the last, both at its full speed. Where it stops it waits as long as the place says; it slows down to a
/// stop and speeds up after it at the rate of its gameobject.</summary>
public sealed class TransportPath
{
    private const int StepsPerLeg = 16;

    private struct Point
    {
        public Vector3 Position;
        /// <summary>The places before and after it on the curve</summary>
        public Vector3 Before, After;
        public int Map;
        /// <summary>In milliseconds</summary>
        public float Wait;
        public bool Stops;
        /// <summary>The end of a piece: it is at the next place at once</summary>
        public bool Jumps;
        /// <summary>Of the curve to the next place</summary>
        public float Length;
    }

    /// <summary>A part of a piece which is gone without a stop</summary>
    private struct Way
    {
        /// <summary>It goes from the first of these places to the last</summary>
        public int From, To;
        public float Length;
        /// <summary>It starts standing, it ends standing</summary>
        public bool SpeedsUp, SlowsDown;
        /// <summary>When it is at the first place, how long it waits there and how long the way takes (ms)</summary>
        public float Arrival, Wait, Duration;
    }

    private readonly Point[] points;
    private readonly Way[] ways;
    private readonly float[] stepLengths;
    private readonly float speed;
    private readonly float acceleration;

    /// <summary>How long a round takes, in milliseconds. 0 = the path can't be followed.</summary>
    public float Period { get; }

    public bool IsValid => Period > 0;

    public TransportPath(ReadOnlySpan<TaxiPathNode> nodes, float speed, float acceleration)
    {
        this.speed = MathF.Max(speed, 0.01f);
        this.acceleration = MathF.Max(acceleration, 0.01f);
        points = CreatePoints(nodes);
        stepLengths = new float[points.Length * StepsPerLeg];
        ways = Array.Empty<Way>();
        if (points.Length < 2)
            return;

        for (int i = 0; i < points.Length; ++i)
            Measure(i);

        var found = new List<Way>();
        float time = 0;
        for (int first = 0; first < points.Length;)
        {
            int last = first;
            while (!points[last].Jumps)
                last++;
            // from the start of the piece to its first stop, from stop to stop, from the last stop to the end
            int from = first;
            for (int i = first; i <= last; ++i)
            {
                if (!points[i].Stops && i != last)
                    continue;
                if (i > from)
                    time = Add(found, from, i, time);
                from = i;
            }
            // a stop at the very end is waited at, then the transport is elsewhere
            if (points[last].Stops)
                time = Add(found, last, last, time);
            first = last + 1;
        }
        ways = found.ToArray();
        Period = time;
    }

    private float Add(List<Way> found, int from, int to, float arrival)
    {
        var way = new Way
        {
            From = from,
            To = to,
            SpeedsUp = points[from].Stops,
            SlowsDown = points[to].Stops,
            Arrival = arrival,
            Wait = points[from].Stops ? points[from].Wait : 0
        };
        for (int i = from; i < to; ++i)
            way.Length += points[i].Length;
        way.Duration = GetDuration(in way);
        found.Add(way);
        return way.Arrival + way.Wait + way.Duration;
    }

    /// <summary>The places the transport passes, in their order</summary>
    private static Point[] CreatePoints(ReadOnlySpan<TaxiPathNode> nodes)
    {
        var result = new List<Point>(nodes.Length);
        for (int start = 0; start < nodes.Length;)
        {
            int end = start;
            while (end + 1 < nodes.Length && (nodes[end].Flags & TaxiPathNode.FlagTeleport) == 0 && nodes[end + 1].Map == nodes[start].Map)
                end++;
            AddPiece(result, nodes.Slice(start, end - start + 1));
            start = end + 1;
        }
        var points = result.ToArray();
        if (points.Length > 0)
            points[^1].Jumps = true; // also when the path ends where it began
        return points;
    }

    private static void AddPiece(List<Point> points, ReadOnlySpan<TaxiPathNode> piece)
    {
        // too short to have places which only give the direction
        int first = piece.Length >= 4 ? 1 : 0;
        int last = piece.Length >= 4 ? piece.Length - 2 : piece.Length - 1;
        for (int i = first; i <= last; ++i)
        {
            ref readonly var node = ref piece[i];
            var point = new Point
            {
                Position = ToVector(in node),
                Before = ToVector(in piece[Math.Max(i - 1, 0)]),
                After = ToVector(in piece[Math.Min(i + 1, piece.Length - 1)]),
                Map = node.Map,
                Jumps = i == last
            };
            // (a stop at a place which only gives the direction is none)
            SetStop(ref point, in node);
            points.Add(point);
        }
    }

    private static void SetStop(ref Point point, in TaxiPathNode node)
    {
        if ((node.Flags & TaxiPathNode.FlagStop) == 0)
            return;
        point.Stops = true;
        point.Wait += node.Delay * 1000f;
    }

    private static Vector3 ToVector(in TaxiPathNode node) => new(node.X, node.Y, node.Z);

    private void Measure(int index)
    {
        ref var point = ref points[index];
        point.Length = 0;
        if (point.Jumps)
            return;
        var previous = point.Position;
        for (int step = 1; step <= StepsPerLeg; ++step)
        {
            var position = GetOnLeg(index, step / (float)StepsPerLeg, out _);
            float length = Vector3.Distance(previous, position);
            stepLengths[index * StepsPerLeg + step - 1] = length;
            point.Length += length;
            previous = position;
        }
    }

    // on the curve from a place to the next one of its piece
    private Vector3 GetOnLeg(int index, float t, out Vector3 direction)
    {
        ref readonly var from = ref points[index];
        ref readonly var to = ref points[index + 1];
        var p0 = from.Before;
        var p1 = from.Position;
        var p2 = to.Position;
        var p3 = to.After;
        float t2 = t * t;
        float t3 = t2 * t;
        direction = 0.5f * ((p2 - p0) + 2 * t * (2 * p0 - 5 * p1 + 4 * p2 - p3) + 3 * t2 * (3 * p1 - p0 - 3 * p2 + p3));
        return 0.5f * (2 * p1 + t * (p2 - p0) + t2 * (2 * p0 - 5 * p1 + 4 * p2 - p3) + t3 * (3 * p1 - p0 - 3 * p2 + p3));
    }

    private float SpeedUpDistance => speed * speed / (2 * acceleration);

    // how long it takes to get that far from standing, and how far it is after that long (seconds)
    private float TimeFromStanding(float distance)
    {
        return distance < SpeedUpDistance
            ? MathF.Sqrt(2 * distance / acceleration)
            : speed / acceleration + (distance - SpeedUpDistance) / speed;
    }

    private float DistanceFromStanding(float seconds)
    {
        float changing = speed / acceleration;
        return seconds < changing ? 0.5f * acceleration * seconds * seconds : SpeedUpDistance + (seconds - changing) * speed;
    }

    private float GetDuration(in Way way)
    {
        if (way.Length <= 0)
            return 0;
        if (way.SpeedsUp && way.SlowsDown)
        {
            // too short to get to the full speed: half of the way faster and faster, half slower and slower
            return 2 * TimeFromStanding(way.Length / 2) * 1000;
        }
        if (way.SpeedsUp || way.SlowsDown)
            return TimeFromStanding(way.Length) * 1000;
        return way.Length / speed * 1000;
    }

    /// <summary>How far of a way it is after the time (in milliseconds) since it left</summary>
    private float DistanceAt(in Way way, float time)
    {
        if (time <= 0)
            return 0;
        if (time >= way.Duration)
            return way.Length;
        float seconds = time / 1000;
        float left = (way.Duration - time) / 1000;
        if (way.SpeedsUp && way.SlowsDown)
            return seconds <= left ? DistanceFromStanding(seconds) : way.Length - DistanceFromStanding(left);
        if (way.SpeedsUp)
            return DistanceFromStanding(seconds);
        if (way.SlowsDown)
            return way.Length - DistanceFromStanding(left);
        return seconds * speed;
    }

    /// <summary>Where the transport is at a time of its path, in milliseconds (any time: the path is gone round and
    /// round). <paramref name="period"/> is how long the server says a round takes, when it is known: the time is
    /// then stretched to the round as it is reckoned here.</summary>
    public bool TryGetPlace(double pathTime, float period, out int map, out Vector3 position, out float orientation)
    {
        map = 0;
        position = default;
        orientation = 0;
        if (!IsValid)
            return false;
        if (period > 0)
            pathTime = pathTime % period * Period / period;
        float time = (float)(pathTime % Period);
        if (time < 0)
            time += Period;

        int found = ways.Length - 1;
        for (int i = 0; i < ways.Length; ++i)
        {
            if (time < ways[i].Arrival + ways[i].Wait + ways[i].Duration)
            {
                found = i;
                break;
            }
        }
        ref readonly var way = ref ways[found];
        float moving = time - way.Arrival - way.Wait;
        if (moving <= 0)
        {
            // it waits
            Place(way.From, 0, out map, out position, out orientation);
            return true;
        }
        float distance = DistanceAt(in way, moving);
        for (int i = way.From; i < way.To; ++i)
        {
            if (distance < points[i].Length)
            {
                Place(i, distance, out map, out position, out orientation);
                return true;
            }
            distance -= points[i].Length;
        }
        Place(way.To, 0, out map, out position, out orientation);
        return true;
    }

    private void Place(int index, float distance, out int map, out Vector3 position, out float orientation)
    {
        ref readonly var point = ref points[index];
        map = point.Map;
        Vector3 direction;
        if (point.Jumps || point.Length <= 0)
        {
            // the end of a piece: it looks the way it came
            position = point.Position;
            direction = point.After - point.Before;
        }
        else
        {
            int step = 0;
            int first = index * StepsPerLeg;
            while (step < StepsPerLeg - 1 && distance > stepLengths[first + step])
                distance -= stepLengths[first + step++];
            float length = stepLengths[first + step];
            float t = (step + (length > 0 ? Math.Clamp(distance / length, 0, 1) : 0)) / StepsPerLeg;
            position = GetOnLeg(index, t, out direction);
        }
        orientation = direction.X == 0 && direction.Y == 0 ? 0 : MathF.Atan2(direction.Y, direction.X);
    }

    /// <summary>The time of the path at which the transport is nearest to a place of a map, -1 when it never is on
    /// that map. For a transport whose time is not known but whose place is.</summary>
    public double FindTimeNear(int map, Vector3 position, float period)
    {
        if (!IsValid)
            return -1;
        double best = -1;
        float bestDistance = float.MaxValue;
        const float Step = 250;
        float round = period > 0 ? period : Period;
        for (float time = 0; time < round; time += Step)
        {
            if (!TryGetPlace(time, period, out var mapAt, out var at, out _) || mapAt != map)
                continue;
            float distance = Vector3.DistanceSquared(at, position);
            if (distance < bestDistance)
            {
                bestDistance = distance;
                best = time;
            }
        }
        return best;
    }
}
