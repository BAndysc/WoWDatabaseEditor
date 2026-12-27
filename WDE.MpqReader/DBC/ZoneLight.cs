using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>An outline on a map with a light of its own, e.g. a cave or a part of a zone (since Cataclysm)</summary>
public class ZoneLight
{
    public readonly uint Id;
    public readonly int Map;
    public readonly uint LightId;
    public readonly float MinZ;
    public readonly float MaxZ;
    public Vector2[] Points = Array.Empty<Vector2>();
    private Vector2 min, max;

    public ZoneLight(uint id, int map, uint lightId, float minZ, float maxZ)
    {
        Id = id;
        Map = map;
        LightId = lightId;
        MinZ = minZ;
        MaxZ = maxZ;
    }

    // the light comes in on both sides of the border
    private const float BlendDistance = 50;

    internal void SetPoints(Vector2[] points)
    {
        Points = points;
        min = new Vector2(float.MaxValue);
        max = new Vector2(float.MinValue);
        foreach (var point in points)
        {
            min = Vector2.Min(min, point);
            max = Vector2.Max(max, point);
        }
    }

    /// <summary>How much of the light there is at a place: 0 = none, a half at the border, 1 = deep inside</summary>
    public float GetWeight(Vector3 position)
    {
        if (Points.Length < 3 || position.X < min.X - BlendDistance || position.Y < min.Y - BlendDistance ||
            position.X > max.X + BlendDistance || position.Y > max.Y + BlendDistance)
            return 0;
        // how far inside, less than zero = outside
        float inside = Math.Min(position.Z - MinZ, MaxZ - position.Z);
        if (inside <= -BlendDistance)
            return 0;
        inside = Math.Min(inside, GetDistanceInside(new Vector2(position.X, position.Y)));
        return Math.Clamp((inside + BlendDistance) / (2 * BlendDistance), 0, 1);
    }

    private float GetDistanceInside(Vector2 place)
    {
        bool isInside = false;
        float nearest = float.MaxValue;
        for (int i = 0, j = Points.Length - 1; i < Points.Length; j = i++)
        {
            Vector2 a = Points[i], b = Points[j];
            if (a.Y > place.Y != b.Y > place.Y && place.X < (b.X - a.X) * (place.Y - a.Y) / (b.Y - a.Y) + a.X)
                isInside = !isInside;
            var edge = b - a;
            float length = edge.LengthSquared();
            float along = length < 0.0001f ? 0 : Math.Clamp(Vector2.Dot(place - a, edge) / length, 0, 1);
            nearest = Math.Min(nearest, Vector2.DistanceSquared(place, a + edge * along));
        }
        float distance = MathF.Sqrt(nearest);
        return isInside ? distance : -distance;
    }
}

public class ZoneLightStore
{
    private readonly Dictionary<int, List<ZoneLight>> byMap = new();

    public ZoneLightStore()
    {
    }

    public ZoneLightStore(IEnumerable<IDbcIterator> lights, IEnumerable<IDbcIterator> points)
    {
        var zones = new Dictionary<uint, ZoneLight>();
        foreach (var row in lights)
            Add(zones, new ZoneLight(row.GetUInt(0), row.GetInt(2), row.GetUInt(3), float.MinValue, float.MaxValue));
        var corners = new Dictionary<uint, List<(int, Vector2)>>();
        foreach (var row in points)
            AddPoint(corners, row.GetUInt(1), row.GetInt(4), new Vector2(row.GetFloat(2), row.GetFloat(3)));
        SetPoints(zones, corners);
    }

    public ZoneLightStore(IEnumerable<IWdcIterator> lights, IEnumerable<IWdcIterator> points)
    {
        var zones = new Dictionary<uint, ZoneLight>();
        foreach (var row in lights)
        {
            // one which only some players see is not the usual light of the place
            if (row.HasField("PlayerConditionID") && row.GetInt("PlayerConditionID") != 0)
                continue;
            bool hasHeights = row.HasField("Zmin");
            Add(zones, new ZoneLight((uint)row.Id, row.GetInt("MapID"), row.GetUInt("LightID"),
                hasHeights ? row.GetFloat("Zmin") : float.MinValue, hasHeights ? row.GetFloat("Zmax") : float.MaxValue));
        }
        var corners = new Dictionary<uint, List<(int, Vector2)>>();
        foreach (var row in points)
            AddPoint(corners, row.GetUInt("ZoneLightID"), row.GetInt("PointOrder"), new Vector2(row.GetFloat("Pos", 0), row.GetFloat("Pos", 1)));
        SetPoints(zones, corners);
    }

    private void Add(Dictionary<uint, ZoneLight> zones, ZoneLight zone)
    {
        zones[zone.Id] = zone;
        if (!byMap.TryGetValue(zone.Map, out var list))
            byMap[zone.Map] = list = new();
        list.Add(zone);
    }

    private static void AddPoint(Dictionary<uint, List<(int, Vector2)>> corners, uint zone, int order, Vector2 point)
    {
        if (!corners.TryGetValue(zone, out var list))
            corners[zone] = list = new();
        list.Add((order, point));
    }

    private void SetPoints(Dictionary<uint, ZoneLight> zones, Dictionary<uint, List<(int Order, Vector2 Point)>> corners)
    {
        foreach (var (id, list) in corners)
        {
            if (!zones.TryGetValue(id, out var zone))
                continue;
            list.Sort(static (a, b) => a.Order.CompareTo(b.Order));
            zone.SetPoints(list.ConvertAll(static corner => corner.Point).ToArray());
        }
        // where a few of them lie over each other, the one of the lower light is on the top
        foreach (var list in byMap.Values)
            list.Sort(static (a, b) => b.LightId.CompareTo(a.LightId));
    }

    /// <summary>The outlines on a map in the order in which their lights are mixed</summary>
    public IReadOnlyList<ZoneLight> GetZones(int map) => byMap.TryGetValue(map, out var list) ? list : Array.Empty<ZoneLight>();
}
