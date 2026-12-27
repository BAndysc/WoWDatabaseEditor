namespace TheEngine.Utils;

/// <summary>Hands out runs of neighbouring slots of something which grows: the first gap which is big enough, else
/// new slots at the end. Gaps which meet become one.</summary>
public sealed class SlotRanges
{
    // the gaps, in the order of their starts
    private readonly List<(int Start, int Count)> free = new();

    /// <summary>The slots which were ever handed out are all below it</summary>
    public int End { get; private set; }

    public int Allocate(int count)
    {
        if (count <= 0)
            throw new ArgumentOutOfRangeException(nameof(count));
        for (int i = 0; i < free.Count; ++i)
        {
            var gap = free[i];
            if (gap.Count < count)
                continue;
            if (gap.Count == count)
                free.RemoveAt(i);
            else
                free[i] = (gap.Start + count, gap.Count - count);
            return gap.Start;
        }
        // a gap at the very end is a part of the new run
        int start = End;
        if (free.Count > 0 && free[^1].Start + free[^1].Count == End)
        {
            start = free[^1].Start;
            free.RemoveAt(free.Count - 1);
        }
        End = start + count;
        return start;
    }

    public void Free(int start, int count)
    {
        int at = 0, end = free.Count;
        while (at < end)
        {
            int middle = (at + end) / 2;
            if (free[middle].Start < start)
                at = middle + 1;
            else
                end = middle;
        }
        if (at < free.Count && start + count == free[at].Start)
        {
            count += free[at].Count;
            free.RemoveAt(at);
        }
        if (at > 0 && free[at - 1].Start + free[at - 1].Count == start)
            free[at - 1] = (free[at - 1].Start, free[at - 1].Count + count);
        else
            free.Insert(at, (start, count));
    }
}
