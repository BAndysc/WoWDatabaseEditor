using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>Where a transport which stays at its place (a lift, a tram) is at a time of its round, from where it was made.</summary>
public readonly struct TransportAnimationKey
{
    /// <summary>The entry of the gameobject</summary>
    public readonly int Transport;
    /// <summary>In milliseconds since the round began</summary>
    public readonly uint Time;
    public readonly float X;
    public readonly float Y;
    public readonly float Z;

    public TransportAnimationKey(int transport, uint time, float x, float y, float z)
    {
        Transport = transport;
        Time = time;
        X = x;
        Y = y;
        Z = z;
    }

    public TransportAnimationKey(IDbcIterator row)
        : this(row.GetInt(1), row.GetUInt(2), row.GetFloat(3), row.GetFloat(4), row.GetFloat(5))
    {
    }

    public TransportAnimationKey(IWdcIterator row)
        : this(row.GetInt("TransportID"), row.GetUInt("TimeIndex"), row.GetFloat("Pos", 0), row.GetFloat("Pos", 1), row.GetFloat("Pos", 2))
    {
    }
}

/// <summary>The rounds of the transports which stay at their place, by the entry of their gameobject.</summary>
public class TransportAnimationStore
{
    private readonly Dictionary<int, TransportAnimationKey[]> rounds = new();

    public TransportAnimationStore(IDBC rows)
    {
        var keys = new List<TransportAnimationKey>((int)rows.RecordCount);
        foreach (var row in rows)
            keys.Add(new TransportAnimationKey(row));
        Group(keys);
    }

    public TransportAnimationStore(IWDC rows)
    {
        var keys = new List<TransportAnimationKey>((int)rows.RecordCount);
        foreach (var row in rows)
            keys.Add(new TransportAnimationKey(row));
        Group(keys);
    }

    public TransportAnimationStore()
    {
    }

    private void Group(List<TransportAnimationKey> keys)
    {
        keys.Sort(static (a, b) => a.Transport != b.Transport ? a.Transport.CompareTo(b.Transport) : a.Time.CompareTo(b.Time));
        for (int start = 0; start < keys.Count;)
        {
            int end = start + 1;
            while (end < keys.Count && keys[end].Transport == keys[start].Transport)
                end++;
            rounds[keys[start].Transport] = keys.GetRange(start, end - start).ToArray();
            start = end;
        }
    }

    /// <summary>In the order of their time. Empty when the gameobject has no round.</summary>
    public ReadOnlySpan<TransportAnimationKey> GetRound(int transport) => rounds.TryGetValue(transport, out var keys) ? keys : default;
}
