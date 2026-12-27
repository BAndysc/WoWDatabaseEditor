namespace WDE.MapSpawns.Models.Phases;

/// <summary>Shapes on the ground, seen from above: around spawns, and borders of areas.</summary>
public static class PhaseShapes
{
    private const int CornerPoints = 8;

    /// <summary>Points which are not further from each other than the distance (also over other points) are one cluster.</summary>
    public static List<List<Vector3>> Cluster(IReadOnlyList<Vector3> points, float distance)
    {
        var cells = new Dictionary<(int x, int y), List<int>>();
        (int x, int y) CellOf(Vector3 p) => ((int)MathF.Floor(p.X / distance), (int)MathF.Floor(p.Y / distance));
        for (int i = 0; i < points.Count; i++)
        {
            var cell = CellOf(points[i]);
            if (!cells.TryGetValue(cell, out var list))
                cells[cell] = list = new List<int>();
            list.Add(i);
        }

        var clusters = new List<List<Vector3>>();
        var visited = new bool[points.Count];
        var queue = new Queue<int>();
        for (int i = 0; i < points.Count; i++)
        {
            if (visited[i])
                continue;
            visited[i] = true;
            queue.Enqueue(i);
            var cluster = new List<Vector3>();
            while (queue.TryDequeue(out var current))
            {
                var point = points[current];
                cluster.Add(point);
                var (cx, cy) = CellOf(point);
                for (int x = cx - 1; x <= cx + 1; x++)
                {
                    for (int y = cy - 1; y <= cy + 1; y++)
                    {
                        if (!cells.TryGetValue((x, y), out var near))
                            continue;
                        foreach (var other in near)
                        {
                            if (visited[other] || Vector3.DistanceSquared(points[other], point) > distance * distance)
                                continue;
                            visited[other] = true;
                            queue.Enqueue(other);
                        }
                    }
                }
            }
            clusters.Add(cluster);
        }
        return clusters;
    }

    /// <summary>A closed line around the points (the first point is repeated at the end), with round corners and a point
    /// at least every <paramref name="step"/>. The heights are those of the closest points.</summary>
    public static List<Vector3> Outline(IReadOnlyList<Vector3> points, float margin, float step)
    {
        var candidates = new List<Vector2>(points.Count * CornerPoints);
        foreach (var point in points)
        {
            for (int i = 0; i < CornerPoints; i++)
            {
                var (sin, cos) = MathF.SinCos(i * MathF.Tau / CornerPoints);
                candidates.Add(new Vector2(point.X + cos * margin, point.Y + sin * margin));
            }
        }

        var hull = ConvexHull(candidates);
        var outline = new List<Vector3>();
        for (int i = 0; i < hull.Count; i++)
        {
            var from = hull[i];
            var to = hull[(i + 1) % hull.Count];
            int parts = Math.Max(1, (int)MathF.Ceiling(Vector2.Distance(from, to) / step));
            for (int part = 0; part < parts; part++)
                outline.Add(WithHeight(Vector2.Lerp(from, to, part / (float)parts), points));
        }
        if (outline.Count > 0)
            outline.Add(outline[0]);
        return outline;
    }

    private static Vector3 WithHeight(Vector2 place, IReadOnlyList<Vector3> points)
    {
        float best = float.MaxValue;
        float height = 0;
        foreach (var point in points)
        {
            float distance = Vector2.DistanceSquared(place, new Vector2(point.X, point.Y));
            if (distance < best)
            {
                best = distance;
                height = point.Z;
            }
        }
        return new Vector3(place, height);
    }

    private static List<Vector2> ConvexHull(List<Vector2> points)
    {
        points.Sort((a, b) => a.X != b.X ? a.X.CompareTo(b.X) : a.Y.CompareTo(b.Y));
        var hull = new List<Vector2>();
        AddHalf(0, points.Count, 1);
        AddHalf(points.Count - 1, -1, -1);
        return hull;

        void AddHalf(int from, int to, int direction)
        {
            int start = hull.Count;
            for (int i = from; i != to; i += direction)
            {
                while (hull.Count >= start + 2 && Cross(hull[^2], hull[^1], points[i]) <= 0)
                    hull.RemoveAt(hull.Count - 1);
                hull.Add(points[i]);
            }
            hull.RemoveAt(hull.Count - 1); // it is the first one of the other half
        }

        static float Cross(Vector2 a, Vector2 b, Vector2 c) => (b.X - a.X) * (c.Y - a.Y) - (b.Y - a.Y) * (c.X - a.X);
    }

    /// <summary>The borders between squares inside and outside, as straight lines as long as possible.</summary>
    /// <param name="size">number of squares on each side</param>
    /// <param name="inside">x, y of the square</param>
    public static List<(int x0, int y0, int x1, int y1)> Borders(int size, Func<int, int, bool> inside)
    {
        var lines = new List<(int, int, int, int)>();
        for (int line = 1; line < size; line++)
        {
            int vertical = -1, horizontal = -1;
            for (int i = 0; i <= size; i++)
            {
                bool isVertical = i < size && inside(line - 1, i) != inside(line, i);
                bool isHorizontal = i < size && inside(i, line - 1) != inside(i, line);
                if (isVertical && vertical < 0)
                    vertical = i;
                else if (!isVertical && vertical >= 0)
                {
                    lines.Add((line, vertical, line, i));
                    vertical = -1;
                }
                if (isHorizontal && horizontal < 0)
                    horizontal = i;
                else if (!isHorizontal && horizontal >= 0)
                {
                    lines.Add((horizontal, line, i, line));
                    horizontal = -1;
                }
            }
        }
        return lines;
    }
}
