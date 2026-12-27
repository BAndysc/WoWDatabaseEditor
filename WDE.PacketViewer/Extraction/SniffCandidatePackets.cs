using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>The packet numbers of a candidate are not unique when several sniffs were compared: this tells the sniff.</summary>
public static class SniffCandidatePackets
{
    /// <returns>The index of the sniff (null = it can't be told) and the packet to look at.</returns>
    public static (int? sniff, int packet) Find(IReadOnlyList<IReadOnlyList<SniffEvent>> sniffs, SniffCandidate candidate)
    {
        if (sniffs.Count == 1)
            return (0, candidate.Packets[0]);
        // the one where this packet is about the same creature
        foreach (var packet in candidate.Packets)
            for (int i = 0; i < sniffs.Count; ++i)
                for (int j = FirstOf(sniffs[i], packet); j < sniffs[i].Count && sniffs[i][j].Packet == packet; ++j)
                    if (sniffs[i][j] is var e && (e.Guid != null && candidate.SniffGuids.Contains(e.Guid) || candidate.Entry != null && e.Entry == candidate.Entry))
                        return (i, packet);
        // not about a creature, e.g. a phase: enough when only one of them has something in this packet
        foreach (var packet in candidate.Packets)
        {
            int? only = null;
            int count = 0;
            for (int i = 0; i < sniffs.Count; ++i)
                if (FirstOf(sniffs[i], packet) is var j && j < sniffs[i].Count && sniffs[i][j].Packet == packet)
                {
                    only = i;
                    count++;
                }
            if (count == 1)
                return (only, packet);
        }
        return (null, candidate.Packets[0]);
    }

    // the events are in the order of the packets
    private static int FirstOf(IReadOnlyList<SniffEvent> events, int packet)
    {
        int low = 0, high = events.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (events[middle].Packet < packet)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }
}
