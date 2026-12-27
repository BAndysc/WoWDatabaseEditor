using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>The lines in the middle of fights: a warning or a shout often comes with a spell, and is a part of its event.</summary>
/// <param name="OfSpells">what the creature says when it casts a spell: all of the lines, each with the other texts it says instead</param>
/// <param name="Others">the lines which come with no spell, the most frequent first</param>
public sealed record SpellLines(ILookup<uint, SceneStep> OfSpells, IReadOnlyList<UnexplainedLine> Others)
{
    public static readonly SpellLines None = new(Array.Empty<(uint Spell, SceneStep Line)>().ToLookup(l => l.Spell, l => l.Line), []);

    /// <summary>The line and the spell are done by one event.</summary>
    private const int TogetherMs = 500;
    /// <summary>In percent: how many of the times of the line are with the spell.</summary>
    private const int MostlyTogether = 80;
    /// <summary>In percent: a spell which is cast mostly without the line has it by accident, or by a chance.</summary>
    private const int MostlySaid = 50;

    public static bool IsForAll(SniffEvent line) => (CreatureTextType?)line.ChatType is null or CreatureTextType.Say or CreatureTextType.Yell or CreatureTextType.Emote or CreatureTextType.BossEmote;

    /// <param name="entry">who speaks</param>
    /// <param name="fights">with their lines and casts</param>
    /// <param name="spells">the ones which a script casts</param>
    /// <param name="explained">the lines of the beginnings of fights and such</param>
    public static SpellLines Find(uint entry, IReadOnlyList<Fight> fights, IReadOnlyCollection<uint> spells, IReadOnlySet<string> explained)
    {
        var times = new Dictionary<string, (SniffEvent First, int Count)>();
        var moments = new List<(string Text, LineMoment Moment)>();
        var together = new Dictionary<(string Text, uint Spell), int>();
        foreach (var fight in fights)
            foreach (var line in fight.Lines)
            {
                var text = line.Text!;
                if (explained.Contains(text))
                    continue;
                times[text] = times.TryGetValue(text, out var said) ? (said.First, said.Count + 1) : (line, 1);
                moments.Add((text, new LineMoment(fight.StartMs is { } start ? (int)(line.TimeMs - start) : null, line.HealthPct)));
                foreach (var spell in fight.Casts.Where(c => Math.Abs(c.TimeMs - line.TimeMs) <= TogetherMs && spells.Contains(c.Spell)).Select(c => c.Spell).Distinct())
                    together[(text, spell)] = together.GetValueOrDefault((text, spell)) + 1;
            }
        if (times.Count == 0)
            return None;

        var casts = fights.SelectMany(f => f.Casts).CountBy(c => c.Spell).ToDictionary();
        var linesOf = together.Where(t => t.Value * 100 >= times[t.Key.Text].Count * MostlyTogether).GroupBy(t => t.Key.Text, t => t.Key.Spell)
            // with several spells it belongs to the rarest one
            .Select(t => (Text: t.Key, Spell: t.MinBy(spell => casts[spell]))).GroupBy(t => (t.Spell, times[t.Text].First.ChatType), t => t.Text); // a shout and a warning come together
        var ofSpells = new List<(uint Spell, SceneStep Line)>();
        var taken = new HashSet<string>();
        foreach (var lines in linesOf)
        {
            var texts = lines.OrderByDescending(text => times[text].Count).ToList();
            var spell = lines.Key.Spell;
            if (texts.Sum(text => together[(text, spell)]) * 100 < casts[spell] * MostlySaid)
                continue;
            taken.UnionWith(texts);
            var first = times[texts[0]].First;
            ofSpells.Add((spell, new SceneStep
            {
                Kind = SceneStepKind.Talk, Entry = entry, Time = 0, Text = first.Text, Id = (uint)(first.Emote ?? 0), Voice = first.Sound ?? 0, ChatType = first.ChatType, Language = first.Language,
                TargetsSelf = true, OtherTexts = texts.Count > 1 ? texts.Skip(1).ToList() : null
            }));
        }
        return new SpellLines(ofSpells.ToLookup(l => l.Spell, l => l.Line), [.. moments.Where(m => !taken.Contains(m.Text)).GroupBy(m => m.Text, m => m.Moment)
            .Select(m => new UnexplainedLine(m.Key, m.ToList())).OrderByDescending(l => l.Moments.Count)]);
    }
}
