namespace WDE.SniffRenderer.Rendering;

/// <summary>A way which is gone again and again until the server says another one: a drake over a camp, a guard
/// round a tower. The server tells it once.</summary>
public sealed class SniffRound
{
    // nobody watches somebody circle for longer, and every lap is kept
    private const long MaxMs = 30 * 60 * 1000;

    /// <summary>When the first lap began, and how long a lap takes (milliseconds)</summary>
    public long Start;
    public float Lap;
    /// <summary>Nothing before this time is recorded: the object was not seen then</summary>
    public long Since = long.MinValue;
    /// <summary>How much of the lap is done at a place, and how it is turned there (NaN = as before)</summary>
    public readonly List<(float Part, Vector3 Place, float Facing)> Steps = new();

    /// <summary>Records the laps after the first one, up to a time: all of them are before what the object does next.</summary>
    public void AddLaps(SniffObject obj, long until)
    {
        if (Lap <= 0)
            return;
        long seen = Math.Max(Start, Since);
        until = Math.Min(until, seen + MaxMs);
        // (it can have gone round many times before it was seen)
        int first = Since > Start ? Math.Max(1, (int)((Since - Start) / Lap)) : 1;
        for (int lap = first; ; ++lap)
        {
            long lapStart = Start + (long)(lap * Lap);
            if (lapStart >= until)
                break;
            foreach (var (part, place, facing) in Steps)
            {
                long at = lapStart + (long)(part * Lap);
                if (at >= until)
                    break;
                if (at <= Since)
                    continue;
                if (!float.IsNaN(facing))
                    obj.Orientation.Add(at, facing);
                obj.AddPosition(at, place);
            }
        }
        obj.MoveSpeed.Add(until, 0);
    }
}
