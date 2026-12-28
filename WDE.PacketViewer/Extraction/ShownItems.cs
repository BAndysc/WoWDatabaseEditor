using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction;

/// <summary>Lists in titles and notes: nobody reads long ones.</summary>
public static class ShownItems
{
    /// <summary>So many are shown in a title and in a note.</summary>
    public const int InTitle = 4, InNote = 5;

    /// <returns>e.g. "a, b, c, …" when there are more</returns>
    public static string First<T>(this IReadOnlyCollection<T> items, int count, Func<T, string?>? describe = null, string separator = ", ") =>
        string.Join(separator, items.Take(count).Select(item => describe == null ? item?.ToString() : describe(item))) + (items.Count > count ? $"{separator}…" : "");
}
