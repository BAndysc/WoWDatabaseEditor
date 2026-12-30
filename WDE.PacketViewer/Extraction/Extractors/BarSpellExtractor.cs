using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>The player controlled a creature, e.g. a vehicle, and got buttons which the database doesn't know: there the player can't do anything with it.</summary>
[AutoRegister]
[SingleInstance]
public class BarSpellExtractor(ICachedDatabaseProvider database, IEnumerable<ICreatureBarSpellProvider> providers) : ISniffCandidateExtractor
{
    public const string CandidateKind = "barspell";

    private readonly ICreatureBarSpellProvider? bars = providers.FirstOrDefault();

    public string Kind => CandidateKind;
    public string Description => "Spells on the action bars of creatures which the player controlled (vehicles), but not in the database";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (bars == null)
            return;
        var controlled = context.Creatures.Where(c => c.Sightings.Exists(s => s.Info.BarSpells.Count > 0) && !context.HasNothingToScript(c.Entry)).GroupBy(c => c.Entry).ToList();
        var known = (await bars.GetSpells([.. controlled.Select(g => g.Key)])).ToLookup(spell => spell.Entry);
        foreach (var ofEntry in controlled)
        {
            token.ThrowIfCancellationRequested();
            if (database.GetCachedCreatureTemplate(ofEntry.Key) is not { } template)
                continue;
            List<SniffedObject> units = [.. ofEntry];
            var bar = Compare(ofEntry.Key, units.SelectMany(u => u.Sightings).SelectMany(s => s.Info.BarSpells), [.. known[ofEntry.Key]], bars.Slots, context.Spells);
            if (bar.Missing.Count > 0)
                result.Add(CandidateOf(template, units, bar, context.Spells, context.AgeOf(units[0]).IsNewer));
        }
    }

    /// <param name="Missing">to add</param>
    /// <param name="Notes">about the others</param>
    internal readonly record struct Bar(IReadOnlyList<CreatureBarSpell> Missing, List<string> Notes);

    /// <param name="entry">of the creature</param>
    /// <param name="seen">the buttons in the order of time</param>
    /// <param name="known">the ones of the database</param>
    /// <param name="slots">so many the database can keep</param>
    /// <param name="spells">of the client</param>
    internal static Bar Compare(uint entry, IEnumerable<SniffBarSpell> seen, IReadOnlyCollection<CreatureBarSpell> known, int slots, IDbcSpellService spells)
    {
        var taken = known.ToDictionary(spell => spell.Slot, spell => spell.Spell);
        var missing = new List<CreatureBarSpell>();
        var notes = new List<string>();
        foreach (var button in seen.Distinct())
        {
            if (taken.ContainsValue(button.Spell))
                continue;
            if (!spells.Exists(button.Spell))
                notes.Add($"Left out: the button {button.Slot + 1} casts {button.Spell}, which the client of the core does not have");
            else if (button.Slot >= slots)
                notes.Add($"Left out: {spells.Named(button.Spell)} is the button {button.Slot + 1}, the database has only {slots}");
            else if (!taken.TryAdd(button.Slot, button.Spell))
                notes.Add($"The button {button.Slot + 1} was {spells.Named(button.Spell)} as well, here it is {spells.Named(taken[button.Slot])}: a spell or a script can swap them");
            else
                missing.Add(new CreatureBarSpell(entry, button.Slot, button.Spell));
        }
        return new Bar([.. missing.OrderBy(spell => spell.Slot)], notes);
    }

    private SniffCandidate CandidateOf(ICreatureTemplate template, List<SniffedObject> units, Bar bar, IDbcSpellService spells, bool isNewer) => new()
    {
        Id = $"{Kind}:{template.Entry}", Kind = Kind, Entry = template.Entry, Notes = isNewer ? [.. bar.Notes, "The sniff is of a newer client: later the creature can have got other spells"] : bar.Notes,
        SniffGuids = [.. units.Select(u => u.GuidString).Take(SniffCandidate.MaxGuids)],
        Packets = [.. units.SelectMany(u => u.Sightings).SelectMany(s => s.Info.BarSpells).Select(button => button.Packet).Distinct().Order().Take(SniffCandidate.MaxPackets)],
        // (the server sends the bar, there is nothing to guess)
        Confidence = isNewer ? ExtractionConfidence.Medium : ExtractionConfidence.High,
        Title = $"{template.Name} ({template.Entry}): the player casts {string.Join(", ", bar.Missing.Select(spell => spells.Named(spell.Spell)))} with it",
        Details = new { buttons = bar.Missing.Select(spell => new { button = spell.Slot + 1, spell = spell.Spell }).ToList() },
        CreateQuery = _ => Task.FromResult<IQuery?>(bars!.Add(bar.Missing, template.Name))
    };
}
