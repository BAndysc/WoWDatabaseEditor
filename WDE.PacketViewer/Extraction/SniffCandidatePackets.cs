using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <param name="Sniff">its index, null = it can't be told</param>
/// <param name="Packet">to look at</param>
public readonly record struct PacketOfSniff(int? Sniff, int Packet);

/// <summary>The packet numbers of a candidate are not unique when several sniffs were compared: this tells the sniff.</summary>
public static class SniffCandidatePackets
{
    /// <returns>The packet to look at.</returns>
    public static PacketOfSniff Find(IReadOnlyList<IReadOnlyList<SniffEvent>> sniffs, SniffCandidate candidate) =>
        Find(sniffs, candidate, candidate.Packets);

    /// <summary>The same for chosen packets of the candidate.</summary>
    public static PacketOfSniff Find(IReadOnlyList<IReadOnlyList<SniffEvent>> sniffs, SniffCandidate candidate, IReadOnlyList<int> packets)
    {
        if (sniffs.Count == 1)
            return new PacketOfSniff(0, packets[0]);
        // the one where this packet is about the same creature
        foreach (var packet in packets)
            for (int i = 0; i < sniffs.Count; ++i)
                for (int j = FirstOf(sniffs[i], packet); j < sniffs[i].Count && sniffs[i][j].Packet == packet; ++j)
                    if (sniffs[i][j] is var e && (e.Guid != null && candidate.SniffGuids.Contains(e.Guid) || candidate.Entry != null && e.Entry == candidate.Entry))
                        return new PacketOfSniff(i, packet);
        // not about a creature, e.g. a phase: enough when only one of them has something in this packet
        foreach (var packet in packets)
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
                return new PacketOfSniff(only, packet);
        }
        return new PacketOfSniff(null, packets[0]);
    }

    /// <returns>The guid of the creature or the object the candidate is about in this packet, null = it is about none.</returns>
    public static string? FindGuid(IReadOnlyList<SniffEvent> events, SniffCandidate candidate, int packet)
    {
        string? ofEntry = null;
        for (int j = FirstOf(events, packet); j < events.Count && events[j].Packet == packet; ++j)
        {
            if (events[j].Guid is not { } guid)
                continue;
            if (candidate.SniffGuids.Contains(guid))
                return guid;
            if (candidate.Entry != null && events[j].Entry == candidate.Entry)
                ofEntry ??= guid;
        }
        return ofEntry ?? (candidate.SniffGuids.Count > 0 ? candidate.SniffGuids[0] : null);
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
