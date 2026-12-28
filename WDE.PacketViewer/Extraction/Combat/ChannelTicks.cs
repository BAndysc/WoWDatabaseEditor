using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>A spell which a creature casts again and again, but only while it channels another one of the same ability, or has the aura of it.</summary>
/// <param name="Spell">the tick</param>
/// <param name="Channel">what makes it</param>
/// <param name="Count">how many ticks there were</param>
public readonly record struct ChannelTick(uint Spell, uint Channel, int Count);

internal static class ChannelTicks
{
    private const int MinTicks = 3;
    /// <summary>For each channel. Else it is a second step, and no tick.</summary>
    private const int TicksOfChannel = 2;
    /// <summary>The last one can come a little after the end.</summary>
    private const int LateMs = 500;

    /// <param name="fights">of one entry</param>
    /// <param name="cast">the spells to look at</param>
    /// <param name="channels">what can make them: also the auras without an end which do something again and again</param>
    /// <param name="spells">for the durations and the names</param>
    public static IReadOnlyList<ChannelTick> Find(IReadOnlyList<Fight> fights, IReadOnlyCollection<uint> cast, IReadOnlyCollection<uint> channels, IDbcSpellService spells)
    {
        var result = new List<ChannelTick>();
        foreach (var channel in channels)
            if (LongestMs(channel, spells) is { } longest)
                foreach (var tick in cast)
                    if (tick != channel && spells.IsPartOf(tick, channel) && CountTicks(fights, tick, channel, longest) is { } count)
                        result.Add(new ChannelTick(tick, channel, count));
        return result;
    }

    /// <returns>null = the spell makes no ticks</returns>
    private static long? LongestMs(uint channel, IDbcSpellService spells) => !spells.Exists(channel) ? null : spells.GetSpellDuration(channel) switch
    {
        { TotalMilliseconds: > 0 and < int.MaxValue } duration => spells.CastTimeOf(channel) + (long)duration.TotalMilliseconds + LateMs,
        _ => spells.IsEndlessAura(channel) && spells.HasAura(channel, a => a == SpellAuraType.PeriodicDummy) ? long.MaxValue : null
    };

    /// <returns>null = it comes at other times, too, or too rarely</returns>
    private static int? CountTicks(IReadOnlyList<Fight> fights, uint tick, uint channel, long longestMs)
    {
        var (ticks, channels) = (0, 0);
        foreach (var casts in fights.Select(f => f.Casts))
        {
            long? begun = null;
            foreach (var cast in casts)
                if (cast.Spell == channel)
                {
                    begun = cast.TimeMs;
                    channels++;
                }
                else if (cast.Spell == tick)
                {
                    if (begun == null || cast.TimeMs - begun > longestMs)
                        return null;
                    ticks++;
                }
        }
        return ticks >= MinTicks && ticks >= channels * TicksOfChannel ? ticks : null;
    }
}
