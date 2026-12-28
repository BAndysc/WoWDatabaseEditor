using System;

namespace WDE.DbcStore.Spells;

/// <summary>The durations of the client data.</summary>
public static class SpellDurations
{
    /// <returns>null = it has none, <see cref="TimeSpan.MaxValue"/> = it never ends</returns>
    public static TimeSpan? FromMilliseconds(long duration) => duration switch
    {
        0 => null,
        < 0 => TimeSpan.MaxValue,
        _ => TimeSpan.FromMilliseconds(duration)
    };
}
