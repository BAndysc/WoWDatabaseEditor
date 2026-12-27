using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>A place on a path which a flight or a transport (a ship, a zeppelin) follows.</summary>
public readonly struct TaxiPathNode
{
    /// <summary>The path jumps from here to its next place, e.g. to another map</summary>
    public const int FlagTeleport = 1;
    /// <summary>What follows the path stops here for <see cref="Delay"/> seconds</summary>
    public const int FlagStop = 2;

    public readonly int PathId;
    public readonly int Index;
    public readonly int Map;
    public readonly float X;
    public readonly float Y;
    public readonly float Z;
    public readonly int Flags;
    /// <summary>In seconds</summary>
    public readonly int Delay;

    public TaxiPathNode(int pathId, int index, int map, float x, float y, float z, int flags, int delay)
    {
        PathId = pathId;
        Index = index;
        Map = map;
        X = x;
        Y = y;
        Z = z;
        Flags = flags;
        Delay = delay;
    }

    public TaxiPathNode(IDbcIterator row)
        : this(row.GetInt(1), row.GetInt(2), row.GetInt(3), row.GetFloat(4), row.GetFloat(5), row.GetFloat(6), row.GetInt(7), row.GetInt(8))
    {
    }

    public TaxiPathNode(IWdcIterator row)
        : this(row.GetInt("PathID"), row.GetInt("NodeIndex"), row.GetInt("ContinentID"), row.GetFloat("Loc", 0), row.GetFloat("Loc", 1),
            row.GetFloat("Loc", 2), row.GetInt("Flags"), row.GetInt("Delay"))
    {
    }
}

/// <summary>The places of every path, in the order in which they are passed.</summary>
public class TaxiPathNodeStore
{
    private readonly Dictionary<int, TaxiPathNode[]> paths = new();

    public TaxiPathNodeStore(IDBC rows)
    {
        var nodes = new List<TaxiPathNode>((int)rows.RecordCount);
        foreach (var row in rows)
            nodes.Add(new TaxiPathNode(row));
        Group(nodes);
    }

    public TaxiPathNodeStore(IWDC rows)
    {
        var nodes = new List<TaxiPathNode>((int)rows.RecordCount);
        foreach (var row in rows)
            nodes.Add(new TaxiPathNode(row));
        Group(nodes);
    }

    public TaxiPathNodeStore()
    {
    }

    private void Group(List<TaxiPathNode> nodes)
    {
        nodes.Sort(static (a, b) => a.PathId != b.PathId ? a.PathId.CompareTo(b.PathId) : a.Index.CompareTo(b.Index));
        for (int start = 0; start < nodes.Count;)
        {
            int end = start + 1;
            while (end < nodes.Count && nodes[end].PathId == nodes[start].PathId)
                end++;
            paths[nodes[start].PathId] = nodes.GetRange(start, end - start).ToArray();
            start = end;
        }
    }

    /// <summary>Empty when there is no such path</summary>
    public ReadOnlySpan<TaxiPathNode> GetPath(int pathId) => paths.TryGetValue(pathId, out var nodes) ? nodes : default;

    public IEnumerable<int> PathIds => paths.Keys;
}
