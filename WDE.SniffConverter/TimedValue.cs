namespace WDE.SniffRenderer.Rendering;

public class TimedValue<T>
{
    private readonly int lerpTime;
    private readonly Func<T, T, float, T> lerpFunc;
    private List<long> timestamps = new();
    private List<T> values = new();

    public TimedValue(Func<T, T, float, T>? lerpFunc = null,
        int lerpTime = 0)
    {
        this.lerpTime = lerpTime;
        this.lerpFunc = lerpFunc ?? ((T a, T b, float t) => a);
    }

    public long? FirstTimestamp => timestamps.Count == 0 ? null : timestamps[0];
    public long? LastTimestamp => timestamps.Count == 0 ? null : timestamps[^1];
    public T? LastValue => values.Count == 0 ? default(T?) : values[^1];

    public void Add(long timestamp, T value, bool interpolateLastIfNeeded = false)
    {
//         var interpolated = interpolateLastIfNeeded ? GetValueAt(timestamp) : default;
        while (timestamps.Count > 0 && timestamps[^1] >= timestamp)
        {
            timestamps.RemoveAt(timestamps.Count - 1);
            values.RemoveAt(values.Count - 1);
        }
        timestamps.Add(timestamp);
        values.Add(value);
    }

    /// <summary>The last change didn't come: something else happened before it</summary>
    public void RemoveLast()
    {
        timestamps.RemoveAt(timestamps.Count - 1);
        values.RemoveAt(values.Count - 1);
        cursor = 0;
    }

    /// <summary>What it was at first became known only later</summary>
    public void ReplaceFirst(T value) => values[0] = value;

    /// <summary>All until a time was guessed, now it is known: one value from since on</summary>
    public void ReplaceAllBefore(long timestamp, long since, T value)
    {
        if (since >= timestamp)
            return;
        int count = timestamps.BinarySearch(timestamp) is var i && i >= 0 ? i : ~i;
        timestamps.RemoveRange(0, count);
        values.RemoveRange(0, count);
        timestamps.Insert(0, since);
        values.Insert(0, value);
        cursor = 0;
    }

    /// <summary>Adds one more event of many: when the time is taken already, it comes a moment later instead of replacing the one before.</summary>
    public void AddEvent(long timestamp, T value)
        => Add(timestamps.Count > 0 ? Math.Max(timestamp, timestamps[^1] + 1) : timestamp, value);

    // last segment index handed out - replay time moves almost monotonically, so the next query
    // nearly always lands on the same or the following segment (single render-thread access)
    private int cursor;

    public T? GetValueAt(long timestamp)
    {
        int count = timestamps.Count;
        if (count == 0)
            return default;
        if (timestamp < timestamps[0])
            return values[0];
        if (timestamp >= timestamps[^1])
            return values[^1];

        // timestamps are strictly increasing (see Add) - find the last one <= timestamp.
        // This runs ~17× per object per frame during replay; try the cached segment (and a few
        // successors) first, fall back to binary search on a rewind or a big jump.
        int i = cursor;
        if (i < 0 || i >= count - 1 || timestamps[i] > timestamp)
            i = -1;
        else
        {
            int steps = 0;
            while (timestamps[i + 1] <= timestamp)
            {
                if (++steps > 4)
                {
                    i = -1;
                    break;
                }
                i++; // i+1 stays < count: timestamp < timestamps[^1] guarantees a later segment
            }
        }

        if (i < 0)
        {
            i = timestamps.BinarySearch(timestamp);
            if (i < 0)
                i = ~i - 1;
        }
        cursor = i;

        // here 0 <= i < Count-1 and timestamps[i] <= timestamp < timestamps[i+1]
        var beforeIPlus1 = timestamps[i + 1] - timestamp;
        float t = 0;
        if (lerpTime > 0 && lerpTime < (timestamps[i + 1] - timestamps[i]))
        {
            if (beforeIPlus1 <= lerpTime)
            {
                t = (timestamp - (timestamps[i + 1] - lerpTime)) / (float)lerpTime;
            }
        }
        else
        {
            t = (timestamp - timestamps[i]) / (float)(timestamps[i + 1] - timestamps[i]);
        }
        return lerpFunc(values[i], values[i + 1], t);
    }

    /// <summary>Index of the entry which counts at the time, -1 before the first one.</summary>
    public int GetIndexAt(long timestamp)
    {
        int i = timestamps.BinarySearch(timestamp);
        return i >= 0 ? i : ~i - 1;
    }

    public int Count => values.Count;

    /// <summary>A recorded value and its time, not interpolated.</summary>
    public (long Time, T Value) GetEntry(int index) => (timestamps[index], values[index]);

    public bool TryAdd(long timestamp, T value)
    {
        if (timestamps.Count > 0 && timestamps[^1] >= timestamp)
            return false; // Do not add if the timestamp is not greater than the last one
        timestamps.Add(timestamp);
        values.Add(value);
        return true;
    }
}