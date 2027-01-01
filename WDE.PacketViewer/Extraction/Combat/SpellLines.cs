using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>The lines without a reason of their own, which always come so long after a spell of the creature: a script waits.</summary>
/// <param name="Spell">which it casts before</param>
/// <param name="After">from the cast to the line</param>
/// <param name="Count">of the lines</param>
/// <param name="Line">all of them</param>
public readonly record struct SpellBeforeLines(uint Spell, TimeRange After, int Count, SceneStep Line);

/// <summary>The lines in the middle of fights: a warning or a shout often comes with a spell, and is a part of its event.</summary>
/// <param name="OfSpells">what the creature says when it casts a spell: all of the lines, each with the other texts it says instead</param>
/// <param name="Others">the lines which come with no spell, the most frequent first</param>
public sealed record SpellLines(ILookup<uint, SceneStep> OfSpells, IReadOnlyList<UnexplainedLine> Others)
{
    /// <summary>null = nothing comes always before the other lines</summary>
    public SpellBeforeLines? Before { get; init; }

    /// <summary>The health of the creature each time it said a text, in percent</summary>
    public ILookup<string, float> HealthOf { get; init; } = Array.Empty<string>().ToLookup(t => t, _ => 0f);

    public static readonly SpellLines None = new(Array.Empty<(uint Spell, SceneStep Line)>().ToLookup(l => l.Spell, l => l.Line), []);

    /// <summary>The line and the spell are done by one event.</summary>
    private const int TogetherMs = 600;
    /// <summary>In percent: how many of the times of the line are with the spell.</summary>
    private const int MostlyTogether = 80;
    /// <summary>In percent: a spell which is cast mostly without the line has it by accident, or by a chance.</summary>
    private const int MostlySaid = 50;

    private const int LongestWaitMs = 10000;
    /// <summary>A script waits always about the same time.</summary>
    private const int WaitSpreadMs = 1500;
    private const int MinWaits = 3;
    /// <summary>Two are enough when both waits are the same.</summary>
    private const int MinSameWaits = 2, SameWaitSpreadMs = 100;

    public static bool IsForAll(SniffEvent line) => (CreatureTextType?)line.ChatType is null or CreatureTextType.Say or CreatureTextType.Yell or CreatureTextType.Emote or CreatureTextType.BossEmote;

    /// <summary>The lines which come each time right after a cast of a creature which is nearly dead. In a fight which was over at once they look like the ones of the beginning.</summary>
    /// <param name="fights">of one entry</param>
    public static IReadOnlySet<string> FindNearDeath(IReadOnlyList<Fight> fights)
    {
        var (texts, others) = (new HashSet<string>(), new HashSet<string>());
        var times = 0;
        foreach (var fight in fights)
            foreach (var line in fight.Lines)
                if (!fight.Casts.Exists(c => c.HealthPct <= CombatPlanner.NearDeathPct && line.TimeMs - c.TimeMs is >= 0 and <= TogetherMs))
                    others.Add(line.Text!);
                else
                {
                    texts.Add(line.Text!);
                    times++;
                }
        texts.ExceptWith(others);
        return times >= MinWaits ? texts : new HashSet<string>();
    }

    /// <param name="entry">who speaks</param>
    /// <param name="fights">with their lines and casts</param>
    /// <param name="spells">the ones which a script casts</param>
    /// <param name="explained">the lines of the beginnings of fights and such</param>
    public static SpellLines Find(uint entry, IReadOnlyList<Fight> fights, IReadOnlyCollection<uint> spells, IReadOnlySet<string> explained)
    {
        var times = new SeenLines();
        var moments = new List<(string Text, LineMoment Moment)>();
        var together = new Dictionary<(string Text, uint Spell), int>();
        foreach (var fight in fights)
            foreach (var line in fight.Lines)
            {
                var text = line.Text!;
                if (explained.Contains(text))
                    continue;
                times.Add(line);
                moments.Add((text, new LineMoment(fight.StartMs is { } start ? (int)(line.TimeMs - start) : null, line.HealthPct) { IsUnhurt = !fight.Health.Exists(h => h.TimeMs <= line.TimeMs), Listener = fight.Listeners.GetValueOrDefault(line.Packet),
                    Called = fight.Called.TryGetValue(line.Packet, out var called) ? called : null }));
                foreach (var spell in fight.Casts.Where(c => Math.Abs(c.TimeMs - line.TimeMs) <= TogetherMs && spells.Contains(c.Spell)).Select(c => c.Spell).Distinct())
                    together[(text, spell)] = together.GetValueOrDefault((text, spell)) + 1;
            }
        if (times.Count == 0)
            return None;

        var casts = fights.SelectMany(f => f.Casts).CountBy(c => c.Spell).ToDictionary();
        var linesOf = together.Where(t => Amounts.IsAtLeast(t.Value, times[t.Key.Text].Count, MostlyTogether)).GroupBy(t => t.Key.Text, t => t.Key.Spell)
            // with several spells it belongs to the rarest one
            .Select(t => (Text: t.Key, Spell: t.MinBy(spell => casts[spell]))).GroupBy(t => (t.Spell, times[t.Text].First.ChatType), t => t.Text); // a shout and a warning come together
        var ofSpells = new List<(uint Spell, SceneStep Line)>();
        var taken = new HashSet<string>();
        foreach (var lines in linesOf)
        {
            var texts = lines.OrderByDescending(text => times[text].Count).ToList();
            var spell = lines.Key.Spell;
            var said = texts.Sum(text => together[(text, spell)]);
            // (once can be an accident, when the spell comes without the line, too)
            if (!Amounts.IsAtLeast(said, casts[spell], MostlySaid) || said == 1 && casts[spell] > 1)
                continue;
            taken.UnionWith(texts);
            ofSpells.Add((spell, SceneStep.Saying(entry, texts.Select(text => times[text].First))));
        }
        var others = fights.SelectMany(f => f.Lines.Where(l => !taken.Contains(l.Text!) && !explained.Contains(l.Text!)).Select(line => (Fight: f, Line: line))).ToList();
        return new SpellLines(ofSpells.ToLookup(l => l.Spell, l => l.Line), [.. moments.Where(m => !taken.Contains(m.Text)).GroupBy(m => m.Text, m => m.Moment)
            .Select(m => new UnexplainedLine(m.Key, m.ToList())).OrderByDescending(l => l.Moments.Count)]) 
        {
            Before = FindBefore(entry, others),
            HealthOf = fights.SelectMany(f => f.Lines).Where(l => l is { Text: not null, HealthPct: not null }).ToLookup(l => l.Text!, l => l.HealthPct!.Value)
        };
    }

    private static SpellBeforeLines? FindBefore(uint entry, IReadOnlyList<(Fight Fight, SniffEvent Line)> lines)
    {
        if (lines.Count < MinSameWaits)
            return null;
        var spread = lines.Count < MinWaits ? SameWaitSpreadMs : WaitSpreadMs;
        var waits = new Dictionary<uint, List<int>>();
        foreach (var (fight, line) in lines)
            foreach (var cast in fight.Casts.Where(c => line.TimeMs - c.TimeMs is > TogetherMs and <= LongestWaitMs).GroupBy(c => c.Spell, c => c.TimeMs))
            {
                if (!waits.TryGetValue(cast.Key, out var ofSpell))
                    ofSpell = waits[cast.Key] = [];
                ofSpell.Add((int)(line.TimeMs - cast.Max()));
            }
        SpellBeforeLines? best = null;
        foreach (var (spell, ms) in waits)
            if (ms.Count == lines.Count && TimeRange.Of(ms) is { } after && after.Max - after.Min <= spread && (best == null || after.Max < best.Value.After.Max))
                best = new SpellBeforeLines(spell, after, ms.Count, SceneStep.Saying(entry, lines.Select(l => l.Line).DistinctBy(l => l.Text)));
        return best;
    }
}
