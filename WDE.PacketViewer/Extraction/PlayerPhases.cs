using System.Collections.Generic;
using System.Linq;
using WDE.Common.Utils;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>The phases which the player had in a sniff: nobody sees a spawn of a phase which they are not in.</summary>
/// <param name="sniff">all events</param>
internal sealed class PlayerPhases(IReadOnlyList<SniffEvent> sniff)
{
    /// <summary>The phase everybody is in on newer clients.</summary>
    public const uint Default = 169;
    /// <summary>What belongs to a new phase can come a moment before the client is told of the phase.</summary>
    private const long SoonMs = 1000;

    private readonly List<SniffEvent> shifts = [.. sniff.Where(e => e is { Type: SniffEventType.PhaseShift, Phases: not null })];

    /// <returns>all which the player had at some time while it was in sight, null = not known</returns>
    public HashSet<uint>? During(SniffObjectInfo info)
    {
        var first = shifts.FindLastIndex(e => e.Packet <= info.FirstPacket);
        if (first < 0)
            return null;
        var phases = new HashSet<uint>(shifts[first].Phases!);
        var seenMs = sniff.TimeOfPacket(info.FirstPacket);
        for (int i = first + 1; i < shifts.Count && (shifts[i].Packet <= info.LastPacket || shifts[i].TimeMs - seenMs <= SoonMs); ++i)
            phases.UnionWith(shifts[i].Phases!);
        return phases;
    }

    /// <param name="had">by the player, null = not known</param>
    /// <param name="spawn">of the spawn, null = the core has masks</param>
    public static bool CanSee(IReadOnlySet<uint>? had, SmallReadOnlyList<int>? spawn)
    {
        if (had == null || spawn is not { Count: > 0 } phases)
            return true;
        foreach (var phase in phases)
            if (phase is 0 or (int)Default || had.Contains((uint)phase))
                return true;
        return false;
    }
}
