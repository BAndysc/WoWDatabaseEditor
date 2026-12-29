using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Combat;

/// <summary>What a script of something else than the creature makes it do already.</summary>
/// <param name="What">the spell, or a line</param>
/// <param name="Text">of the line</param>
/// <param name="Script">of a stop of its path, of a spell, of an event...</param>
public readonly record struct DeedOfOther(AmbientKey What, string? Text, SniffScriptUse Script)
{
    public string Describe(IDbcSpellService spells) => Describe(Text is { } text ? $"'{text}'" : spells.Named(What.Spell), Script);

    public static string Describe(string what, SniffScriptUse script) => $"Not in the draft: {what}. {script} does it already";
}

/// <summary>What scripts besides the ones of the creatures make them do: with a draft they would do it twice.</summary>
public sealed class ScriptsOfOthers
{
    public static readonly ScriptsOfOthers None = new([], new TextUsages());

    private readonly ILookup<uint, ScriptedCastUse> casts;
    private readonly TextUsages texts;

    internal ScriptsOfOthers(IReadOnlyList<ScriptedCastUse> casts, TextUsages texts)
    {
        this.casts = casts.ToLookup(c => c.Spell);
        this.texts = texts;
    }

    /// <summary>Reads what the database has of what was seen.</summary>
    /// <param name="usage">null = in the core only creatures have such scripts</param>
    /// <param name="ambient">what the creatures did outside of fights</param>
    /// <param name="lines">what they said, besides the lines of these records</param>
    public static async Task<ScriptsOfOthers> Load(ISniffScriptUsageProvider? usage, IReadOnlyCollection<AmbientRecord> ambient, IEnumerable<string> lines) => usage == null ? None
        : new ScriptsOfOthers(await usage.FindCasts([.. ambient.Select(r => r.Entry)], [.. ambient.SelectMany(r => r.Spells).Distinct()]),
            await usage.FindTexts([.. lines.Concat(ambient.SelectMany(r => r.Texts)).Distinct()]));

    /// <returns>null = no other script makes it cast the spell</returns>
    public SniffScriptUse? CastOf(AmbientRecord record, uint spell)
    {
        foreach (var cast in casts[spell])
            // (the script of a spell belongs to the ones which it hits)
            if (cast.Caster == record.Entry || cast is { Caster: null, Script: { Table: DbScriptTable.Spell, Id: var hit } } && record.WasHitBy((uint)hit))
                return cast.Script;
        return null;
    }

    /// <returns>null = no dbscript says it</returns>
    public SniffScriptUse? LineOf(uint entry, string text)
    {
        foreach (var script in texts.Of(text)?.Scripts ?? [])
            if (script.Table is { } table && (table != DbScriptTable.CreatureDeath || script.Id == entry))
                return script;
        return null;
    }

    /// <summary>The own script can start a relay.</summary>
    private SniffScriptUse? LineOfOther(uint entry, string text) =>
        LineOf(entry, text) is { Table: not DbScriptTable.Relay } script && !texts.Of(text)!.Scripts.Contains(new SniffScriptUse(null, entry)) ? script : null;

    /// <summary>Takes it out of what a draft can have.</summary>
    public void TakeOut(IEnumerable<AmbientRecord> records)
    {
        foreach (var record in records)
        {
            var others = new List<DeedOfOther>();
            foreach (var spell in record.Spells)
                if (CastOf(record, spell) is { } script)
                    others.Add(new DeedOfOther(AmbientKey.Of(spell), null, script));
            var texts = record.Texts;
            var lines = texts.Select(text => (Text: text, Script: LineOfOther(record.Entry, text))).ToList();
            // (a random choice stays whole when the script has only some of its lines)
            if (lines.TrueForAll(l => l.Script != null))
                others.AddRange(lines.Select(l => new DeedOfOther(AmbientKey.Lines, l.Text, l.Script!.Value)));
            record.TakeOut(others);
        }
    }

    /// <summary>The lines which no other script says.</summary>
    /// <param name="entry">who says them</param>
    /// <param name="lines">of its fights, its spawn and its death</param>
    /// <param name="notes">get the ones which are left out</param>
    public IReadOnlyList<CombatLine> Without(uint entry, IReadOnlyList<CombatLine> lines, List<string> notes)
    {
        var left = new List<CombatLine>(lines.Count);
        foreach (var line in lines)
            if (line.Line.Text is { } text && LineOfOther(entry, text) is { } script && line.Line.OtherTexts.All(t => LineOfOther(entry, t) != null))
                notes.Add(DeedOfOther.Describe($"'{text}'", script));
            else
                left.Add(line);
        return left;
    }
}
