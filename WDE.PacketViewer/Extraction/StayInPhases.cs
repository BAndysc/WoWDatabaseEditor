using System;
using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>All phases of something which was in sight while the player went from one phase to the next.</summary>
/// <param name="last">it came or went together with this one</param>
/// <param name="phasesOf">of a phase shift, without the ones which everybody has</param>
internal sealed class StayInPhases(uint last, Func<SniffEvent, List<uint>> phasesOf)
{
    /// <summary>What belongs to a phase goes so soon after it.</summary>
    private const long SameMomentMs = 1000;
    /// <summary>What stays so much longer is not only of the phase before.</summary>
    private const long StaysMs = 3000;

    private readonly SortedSet<uint> phases = [last];
    private bool wentWithPhase;
    /// <summary>The player had several at once, or none: nobody knows which one it was.</summary>
    private bool isUnclear;

    /// <summary>In order. null = it is only known to be in one.</summary>
    public List<uint>? All => wentWithPhase && !isUnclear && phases.Count > 1 ? [.. phases] : null;

    /// <param name="events">of the object, in one sniff</param>
    /// <param name="shifts">the phase shifts of the same sniff</param>
    public void Add(IEnumerable<SniffEvent> events, IReadOnlyList<SniffEvent> shifts)
    {
        long? since = null;
        foreach (var e in events)
            if (e.Type is SniffEventType.Spawn or SniffEventType.InRange)
                since ??= e.TimeMs;
            else if (e.Type is SniffEventType.OutOfRange or SniffEventType.Despawn && since is { } from)
            {
                since = null;
                AddSight(shifts, from, e.TimeMs);
            }
    }

    private void AddSight(IReadOnlyList<SniffEvent> shifts, long from, long until)
    {
        for (int i = 0; i < shifts.Count && shifts[i].TimeMs <= until; ++i)
        {
            if (until - shifts[i].TimeMs <= SameMomentMs && shifts[i].PhasesRemoved?.Contains(last) == true)
                wentWithPhase = true;
            var end = i + 1 < shifts.Count ? Math.Min(shifts[i + 1].TimeMs, until) : until;
            if (end - Math.Max(shifts[i].TimeMs, from) <= StaysMs)
                continue;
            if (phasesOf(shifts[i]) is [var only])
                phases.Add(only);
            else
                isUnclear = true;
        }
    }
}
