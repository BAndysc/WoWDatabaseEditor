using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>A creature which speaks each time when another one speaks: the script of one often speaks for both.</summary>
/// <param name="Entry">of the other one</param>
/// <param name="Lines">so many lines come together with lines of the other one</param>
/// <param name="All">all its lines</param>
internal readonly record struct SpeakingPartner(uint Entry, int Lines, int All)
{
    /// <summary>Nobody waits longer for an answer.</summary>
    private const int TalkMs = 10_000;
    private const int MostLines = 75;
    /// <summary>A single line can come at the same time by chance.</summary>
    private const int MinLines = 2;

    /// <param name="sniffs">the events of each, in the order of time</param>
    /// <param name="entry">who speaks</param>
    /// <param name="canBe">who can be the partner</param>
    /// <returns>null = it speaks alone</returns>
    public static SpeakingPartner? Find(IEnumerable<IReadOnlyList<SniffEvent>> sniffs, uint entry, Func<uint, bool> canBe)
    {
        var all = 0;
        var together = new Dictionary<uint, int>();
        var others = new HashSet<uint>();
        foreach (var events in sniffs)
            foreach (var line in events)
            {
                if (line.Entry != entry || !IsLine(line))
                    continue;
                ++all;
                others.Clear();
                for (int i = events.FirstAt(line.TimeMs - TalkMs); i < events.Count && events[i].TimeMs <= line.TimeMs + TalkMs; ++i)
                    if (events[i] is { Entry: > 0 and var other } e && other != entry && IsLine(e) && others.Add(other) && canBe(other))
                        together[other] = together.GetValueOrDefault(other) + 1;
            }
        if (together.Count == 0)
            return null;
        var (partner, lines) = together.MaxBy(t => t.Value);
        return lines >= MinLines && Amounts.IsAtLeast(lines, all, MostLines) ? new SpeakingPartner(partner, lines, all) : null;
    }

    private static bool IsLine(SniffEvent e) => e is { Type: SniffEventType.Chat, IsOfCreature: true } && e.InCombat != true;
}
