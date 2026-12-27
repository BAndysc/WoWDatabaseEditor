using TheMaths;

namespace WDE.MapRenderer.Managers.Weather;

/// <summary>
/// How high the ground, the roofs and the bridges are around the camera: nothing falls below them. A square of cells
/// which goes along with the camera: a cell keeps its slot, only those which the camera comes to are looked up anew.
/// </summary>
public sealed class WeatherCover
{
    /// <summary>Must match weather.vert</summary>
    public const int Size = 32;
    public const float CellSize = 2;
    public const float Unknown = -1_000_000;
    private const int FramesPerOldCell = 3;

    private readonly float[] heights = new float[Size * Size];
    private readonly (int X, int Y)[] cells = new (int, int)[Size * Size];
    private int next;
    private int frames;

    public WeatherCover() => Clear();

    public ReadOnlySpan<float> Heights => heights;

    public void Clear()
    {
        Array.Fill(heights, Unknown);
        Array.Fill(cells, (int.MinValue, int.MinValue));
    }

    public static int GetSlot(int x, int y) => (y & (Size - 1)) * Size + (x & (Size - 1));

    public float GetHeight(float x, float y)
    {
        var cell = ((int)MathF.Floor(x / CellSize), (int)MathF.Floor(y / CellSize));
        int slot = GetSlot(cell.Item1, cell.Item2);
        return cells[slot] == cell ? heights[slot] : Unknown;
    }

    /// <summary>Looks up a few cells around the place, the new ones first. When there are none, one of the old ones is looked
    /// up again now and then: the world around loads later than the camera comes there.</summary>
    /// <param name="budget">how many new cells</param>
    /// <param name="findTop">the highest thing at a place, null when there is nothing</param>
    public void Update(Vector3 center, int budget, Func<float, float, float?> findTop)
    {
        int left = (int)MathF.Floor(center.X / CellSize) - Size / 2;
        int bottom = (int)MathF.Floor(center.Y / CellSize) - Size / 2;
        // what is out of date must not hide anything until it is looked up
        int found = 0;
        for (int y = bottom; y < bottom + Size; ++y)
        {
            for (int x = left; x < left + Size; ++x)
            {
                int slot = GetSlot(x, y);
                if (cells[slot] == (x, y))
                    continue;
                if (found < budget)
                {
                    LookUp(slot, x, y, findTop);
                    found++;
                }
                else
                    heights[slot] = Unknown;
            }
        }
        if (found > 0 || ++frames % FramesPerOldCell != 0)
            return;
        next = (next + 1) % heights.Length;
        var (oldX, oldY) = cells[next];
        LookUp(next, oldX, oldY, findTop);
    }

    private void LookUp(int slot, int x, int y, Func<float, float, float?> findTop)
    {
        cells[slot] = (x, y);
        heights[slot] = findTop((x + 0.5f) * CellSize, (y + 0.5f) * CellSize) ?? Unknown;
    }
}
