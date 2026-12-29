using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>Finds the spells which many creatures cast in the same moment, again and again: something tells all of them to do it, and no timers of their own.</summary>
internal sealed class CommonSignals
{
    /// <summary>In one update of the server.</summary>
    private const int SameMomentMs = 50;
    /// <summary>With itself.</summary>
    private const int FewestCasters = 3;
    private const int FewestSignals = 3;
    /// <summary>In percent of the casts of the entry.</summary>
    private const int MostCasts = 75;

    private readonly record struct Caster(uint Entry, uint Spell);

    private sealed class Casts
    {
        public int All, Common;
        /// <summary>When the last signal came.</summary>
        public long? LastSignal;
        public int Signals;
    }

    private readonly Dictionary<Caster, Casts> casts = new();

    public CommonSignals(IEnumerable<IReadOnlyList<SniffEvent>> sniffs)
    {
        foreach (var events in sniffs)
            foreach (var ofSpell in events.Where(e => e is { Type: SniffEventType.SpellCast, IsOfCreature: true, Spell: not null, Triggered: not true }).GroupBy(e => e.Spell!.Value))
                Add(ofSpell.Key, [.. ofSpell]);
    }

    /// <param name="spell">of all of the casts</param>
    /// <param name="events">the casts of one sniff, in order</param>
    private void Add(uint spell, List<SniffEvent> events)
    {
        foreach (var known in casts.Values)
            known.LastSignal = null;
        for (int from = 0, to; from < events.Count; from = to)
        {
            var start = events[from].TimeMs;
            for (to = from + 1; to < events.Count && events[to].TimeMs - start <= SameMomentMs; ++to) { }
            var together = events.GetRange(from, to - from);
            var isSignal = together.DistinctBy(e => e.Guid).Count() >= FewestCasters;
            foreach (var e in together)
            {
                var caster = new Caster(e.Entry ?? 0, spell);
                if (!casts.TryGetValue(caster, out var seen))
                    seen = casts[caster] = new Casts();
                seen.All++;
                if (!isSignal)
                    continue;
                seen.Common++;
                if (seen.LastSignal != start)
                    (seen.LastSignal, seen.Signals) = (start, seen.Signals + 1);
            }
        }
    }

    public bool IsSignal(uint entry, uint spell) =>
        casts.TryGetValue(new Caster(entry, spell), out var seen) && seen.Signals >= FewestSignals && Amounts.IsAtLeast(seen.Common, seen.All, MostCasts);
}
