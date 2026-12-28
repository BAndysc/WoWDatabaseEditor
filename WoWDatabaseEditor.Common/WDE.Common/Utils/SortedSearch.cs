using System;
using System.Collections.Generic;

namespace WDE.Common.Utils;

/// <summary>Binary searches in lists which are sorted by a number, e.g. a time. Give static lambdas: they don't allocate.</summary>
public static class SortedSearch
{
    /// <param name="sorted">by the key</param>
    /// <param name="key">to look for</param>
    /// <param name="keyOf">the key of an element</param>
    /// <returns>the index of the first element with this key or a greater one, the count of the elements when there is none</returns>
    public static int FirstFrom<T>(this IReadOnlyList<T> sorted, long key, Func<T, long> keyOf)
    {
        int low = 0, high = sorted.Count;
        while (low < high)
        {
            var middle = (low + high) >>> 1;
            if (keyOf(sorted[middle]) < key)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    /// <param name="sorted">by the key</param>
    /// <param name="key">to look for</param>
    /// <param name="keyOf">the key of an element</param>
    /// <returns>the index of the last element with this key or a smaller one, -1 when there is none</returns>
    public static int LastUntil<T>(this IReadOnlyList<T> sorted, long key, Func<T, long> keyOf) =>
        key == long.MaxValue ? sorted.Count - 1 : sorted.FirstFrom(key + 1, keyOf) - 1;
}
