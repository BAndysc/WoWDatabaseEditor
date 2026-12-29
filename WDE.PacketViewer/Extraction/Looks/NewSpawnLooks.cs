using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Models;

namespace WDE.PacketViewer.Extraction.Looks;

/// <summary>What a new spawn has and the other creatures of its entry do not: it needs an addon row of its own.</summary>
/// <param name="Difference">to the row of the entry</param>
/// <param name="State">when it came into sight</param>
/// <param name="Template">the row of the entry, null = it has none</param>
/// <param name="LeftOut">auras of the entry which it never had</param>
public sealed record NewSpawnLook(LookDifference Difference, SniffCreatureState State, ICreatureTemplateAddon? Template, IReadOnlyList<uint> LeftOut);

/// <summary>Finds what new spawns have for themselves. Used for one extraction.</summary>
public sealed class NewSpawnLooks(CreatureLookReader reader, ICachedDatabaseProvider database, SniffExtractionContext context)
{
    private readonly Dictionary<uint, List<CreatureLook>> ofEntries = new();

    /// <param name="units">the creature, once for each time it was there</param>
    /// <param name="hasRow">it gets an addon row of its own anyway, e.g. for its path: that one hides the row of the entry</param>
    /// <returns>null = the row of the entry is enough</returns>
    public async Task<NewSpawnLook?> Of(IReadOnlyList<SniffedObject> units, bool hasRow)
    {
        var entry = units[0].Entry;
        var template = await database.GetCreatureTemplateAddon(entry);
        var own = await reader.LooksOf(units, template, context.SwitchedAuras);
        if (own.Count == 0)
            return null;
        var difference = own.Select(l => l.Difference).Aggregate(LookDifference.Common);
        var leftOut = reader.AurasOfOthers(template, own, context.SeenAuras);
        if (!difference.Any && leftOut.Count == 0)
            return null;

        if (!ofEntries.TryGetValue(entry, out var all))
            all = ofEntries[entry] = await reader.LooksOf(context.Creatures.Where(c => c.Entry == entry && !c.IsSummon && !c.IsPassenger), template, context.SwitchedAuras);
        // (its next one will look different)
        if (own.Count == 1 && CreatureLook.AreRandom(all))
            return null;
        // the entry gets what they have in common, with the suggestion for its own row
        if (!hasRow && leftOut.Count == 0 && difference == (reader.CommonOfEntry(all, context.CreatureSpawns[entry]) ?? reader.SharedOfEntry(all, context.CreatureSpawns[entry])))
            return null;
        // some fly and some don't: they were only seen in the middle of a flight
        if (all.Select(l => l.State.AnimTier).Distinct().Count() > 1)
            difference = difference with { AnimTier = null };
        return difference.Any || leftOut.Count > 0 ? new NewSpawnLook(difference, own[0].State, template, leftOut) : null;
    }

    public string NoteOf(NewSpawnLook look)
    {
        var has = look.Difference.Any ? $"{reader.Describe(look.Difference)}" : null;
        var lacks = look.LeftOut.Count > 0 ? $"without {reader.NamesOf(look.LeftOut)}" : null;
        return $"It does not look like the entry in the database ({string.Join(", ", new[] { has, lacks }.OfType<string>())}): it gets an addon row of its own";
    }

    public CreatureAddonUpdate UpdateOf(NewSpawnLook look, uint guid, string comment) =>
        reader.UpdateOf(new AddonRow(guid, false, false, look.Template, look.LeftOut), look.State, look.Difference, comment);
}
