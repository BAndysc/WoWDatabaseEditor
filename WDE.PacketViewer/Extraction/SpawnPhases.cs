using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>The phases in which something was seen.</summary>
internal sealed class SpawnPhases(IReadOnlyList<SniffEventCollector> sniffs)
{
    /// <summary>The phase everybody is in on newer clients.</summary>
    private const uint DefaultPhase = 169;

    private readonly List<List<SniffEvent>> shifts = [.. sniffs.Select(s => s.Events.Where(e => e.Type == SniffEventType.PhaseShift).ToList())];

    /// <returns>the ones it came or went with, or else the ones of the player at that time</returns>
    public List<uint> Of(SniffedObject item)
    {
        if (FoundFor(item) is { } found)
            return found;
        var (sniff, info) = item.Sightings[0];
        var shift = shifts[sniff].LastOrDefault(e => e.Packet <= info.FirstPacket);
        return shift?.Phases?.Where(p => p != 0 && p != DefaultPhase).Distinct().ToList() ?? [];
    }

    /// <returns>null = it didn't come or go with a phase</returns>
    public static List<uint>? FoundFor(SniffedObject item) =>
        item.Sightings.Select(s => s.Info.Phases).Where(p => p != null).MinBy(p => p!.Count);
}
