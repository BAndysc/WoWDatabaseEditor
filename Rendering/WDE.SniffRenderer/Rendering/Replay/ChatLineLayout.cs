namespace WDE.SniffRenderer.Rendering;

/// <summary>Where the lines of a long text are, so that only those which are seen have to be drawn.</summary>
public sealed class ChatLineLayout
{
    private readonly List<int> lines = new();
    // the bottom of each line: the top of the next one
    private readonly List<float> bottoms = new();
    private int next;

    public int Count => lines.Count;

    public float Height => Count == 0 ? 0 : bottoms[^1];

    public int LineAt(int row) => lines[row];

    public float TopOf(int row) => row == 0 ? 0 : bottoms[row - 1];

    public float BottomOf(int row) => bottoms[row];

    /// <param name="first">the first line which can be shown</param>
    public void Reset(int first)
    {
        lines.Clear();
        bottoms.Clear();
        next = first;
    }

    /// <summary>Adds the lines which come after the ones it has</summary>
    /// <param name="last">the last line to add</param>
    /// <param name="isShown">false = the line is left out</param>
    /// <param name="heightOf">with the gap to the next line</param>
    public void Extend(int last, Func<int, bool> isShown, Func<int, float> heightOf)
    {
        for (; next <= last; ++next)
        {
            if (!isShown(next))
                continue;
            float top = Height;
            lines.Add(next);
            bottoms.Add(top + heightOf(next));
        }
    }

    /// <summary>The first row which is not wholly above a place</summary>
    public int RowAt(float y)
    {
        int found = bottoms.BinarySearch(y);
        return found >= 0 ? found + 1 : ~found;
    }

    /// <summary>The last row whose line is not after a line, -1 when there is none</summary>
    public int LastRowUntil(int line)
    {
        int found = lines.BinarySearch(line);
        return found >= 0 ? found : ~found - 1;
    }
}
