using System.Collections.Generic;
using WDE.Common.Utils;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>The events of a sniff are in the order of their packets and of the time.</summary>
public static class SniffEventSearch
{
    /// <returns>the index of the first event at that time or later</returns>
    public static int FirstAt(this IReadOnlyList<SniffEvent> events, long timeMs) => events.FirstFrom(timeMs, static e => e.TimeMs);

    /// <returns>the index of the first event of that packet or of a later one</returns>
    public static int FirstOfPacket(this IReadOnlyList<SniffEvent> events, int packet) => events.FirstFrom(packet, static e => e.Packet);

    /// <returns>when the packet came, null = it is after the last event</returns>
    public static long? TimeOfPacket(this IReadOnlyList<SniffEvent> events, int packet) => events.FirstOfPacket(packet) is var i && i < events.Count ? events[i].TimeMs : null;
}
