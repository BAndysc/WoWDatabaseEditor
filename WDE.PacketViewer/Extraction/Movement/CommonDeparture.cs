using System;
using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>Many creatures of an entry begin to walk in the same moment: something calls all of them, and none has a path.</summary>
/// <param name="Others">who go with it</param>
/// <param name="Packet">of the first move</param>
internal readonly record struct CommonDeparture(int Others, int Packet)
{
    /// <summary>Two or three can walk together on their path.</summary>
    private const int FewestOthers = 3;
    /// <summary>In one update of the server.</summary>
    private const int SameMomentMs = 300;

    /// <param name="sniffs">where it was seen</param>
    /// <param name="units">one spawn, in each of its lives</param>
    /// <returns>null = it goes alone</returns>
    public static CommonDeparture? Find(IReadOnlyList<SniffEventCollector> sniffs, IReadOnlyList<SniffedObject> units)
    {
        foreach (var unit in units)
            foreach (var track in unit.Tracks)
                if (Find(sniffs[track.Sniff].Events, unit.Entry, unit.GuidString, track.FirstPacket) is { } found)
                    return found;
        return null;
    }

    /// <param name="events">of the sniff</param>
    /// <param name="entry">of the creature</param>
    /// <param name="guid">of the creature</param>
    /// <param name="packet">of its move</param>
    internal static CommonDeparture? Find(IReadOnlyList<SniffEvent> events, uint entry, string guid, int packet)
    {
        var (low, high) = (0, events.Count);
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (events[middle].Packet < packet)
                low = middle + 1;
            else
                high = middle;
        }
        if (low == events.Count)
            return null;
        var time = events[low].TimeMs;
        var (others, first) = (new HashSet<string>(), packet);
        for (int i = events.FirstAt(time - SameMomentMs); i < events.Count && events[i].TimeMs <= time + SameMomentMs; ++i)
            if (events[i] is { Type: SniffEventType.Move, InCombat: not true, Guid: { } other } move && move.Entry == entry && other != guid)
            {
                others.Add(other);
                first = Math.Min(first, move.Packet);
            }
        return others.Count >= FewestOthers ? new CommonDeparture(others.Count, first) : null;
    }

    public string Describe() => $"No path is written: {Others} others of the entry began to walk in the same moment (packet {Packet}). Something calls all of them, e.g. a talk or an event: see sniff_scene_draft from that packet on";
}
