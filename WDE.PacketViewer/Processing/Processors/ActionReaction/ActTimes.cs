using System;
using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Processing.Processors.ActionReaction;

/// <summary>Something which the creatures of an entry do.</summary>
/// <param name="Entry">of the one who does it</param>
/// <param name="Type">what it is</param>
/// <param name="Id">the spell, the emote, the sound or the text</param>
internal readonly record struct ActOfEntry(uint Entry, SniffEventType Type, uint Id)
{
    public static ActOfEntry Of(SniffEvent e) => new(e.Entry ?? 0, e.Type, IdOf(e));

    public static uint IdOf(SniffEvent e) => e.Type == SniffEventType.Chat ? StableHash(e.Text) : e.Spell ?? (uint?)e.Emote ?? e.Sound ?? e.Id ?? 0;

    private static uint StableHash(string? text)
    {
        uint hash = 2166136261;
        if (text != null)
            foreach (var c in text)
                hash = (hash ^ c) * 16777619;
        return hash;
    }
}

/// <summary>When the creatures of the entries did what, to tell which acts belong together.</summary>
internal sealed class ActTimes
{
    /// <summary>What belongs together happens that close to each other.</summary>
    public const int SameMomentMs = 1000;
    /// <summary>What happened together only once can be a coincidence.</summary>
    private const int TogetherCount = 2;

    private readonly Dictionary<ActOfEntry, List<long>> times = new();
    private readonly Dictionary<(ActOfEntry One, ActOfEntry Other), bool> known = new();

    /// <summary>In the order of time.</summary>
    public void Add(ActOfEntry act, long time)
    {
        if (!times.TryGetValue(act, out var ofAct))
            ofAct = times[act] = [];
        // several at the same moment are one time
        if (ofAct.Count == 0 || time - ofAct[^1] > SameMomentMs)
            ofAct.Add(time);
    }

    /// <summary>Most of the times when the one happens the other one does, too, and the other way round.</summary>
    public bool AreAlwaysTogether(ActOfEntry one, ActOfEntry other)
    {
        if (known.TryGetValue((one, other), out var together))
            return together;
        if (times.TryGetValue(one, out var ofOne) && times.TryGetValue(other, out var ofOther))
        {
            var both = CountTogether(ofOne, ofOther);
            together = both >= TogetherCount && both * 2 > ofOne.Count && both * 2 > ofOther.Count;
        }
        return known[(one, other)] = together;
    }

    private static int CountTogether(List<long> one, List<long> other)
    {
        int both = 0;
        for (int i = 0, k = 0; i < one.Count && k < other.Count;)
            if (Math.Abs(one[i] - other[k]) <= SameMomentMs)
            {
                ++both;
                ++i;
                ++k;
            }
            else if (one[i] < other[k])
                ++i;
            else
                ++k;
        return both;
    }
}
