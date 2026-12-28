using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Emote states, stand states, mounts and permanent auras which creatures have when they come in sight.</summary>
[AutoRegister]
[SingleInstance]
public class CreatureAddonExtractor : ISniffCandidateExtractor
{
    private const byte StandStateDead = 7;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly IParameterFactory parameters;
    private readonly IQueryGenerator<CreatureAddonUpdate> addons;
    private readonly CreatureAddonColumns columns;

    public CreatureAddonExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IParameterFactory parameters,
        IQueryGenerator<CreatureAddonUpdate> addons, IEnumerable<ICreatureAddonSchemaInfoProvider> schema)
    {
        this.database = database;
        this.spells = spells;
        this.parameters = parameters;
        this.addons = addons;
        columns = schema.Aggregate(CreatureAddonColumns.None, (all, s) => all | s.Columns);
    }

    public string Kind => "addon";
    public string Description => "Emote state, stand state, mount and permanent auras missing in creature_addon / creature_template_addon";

    public sealed record Difference(uint? Mount, byte? StandState, byte? AnimTier, byte? VisFlags, byte? Sheath, uint? Emote, string Auras)
    {
        public bool Any => Mount.HasValue || StandState.HasValue || AnimTier.HasValue || VisFlags.HasValue || Sheath.HasValue || Emote.HasValue || Auras.Length > 0;
    }

    /// <summary>How a unit looked.</summary>
    /// <param name="Unit">that was seen</param>
    /// <param name="State">when it came into sight</param>
    /// <param name="Own">the addon of the spawn itself, null = it has none</param>
    /// <param name="Difference">to what the database gives it</param>
    private sealed record Look(SniffedObject Unit, SniffCreatureState State, ICreatureAddon? Own, Difference Difference);

    /// <summary>The row which has to change.</summary>
    /// <param name="Key">entry or guid</param>
    /// <param name="IsTemplate">true = of the entry</param>
    /// <param name="Exists">false = it is a new row</param>
    /// <param name="Current">what the units have now, from any row</param>
    private readonly record struct AddonRow(uint Key, bool IsTemplate, bool Exists, IBaseCreatureAddon? Current);

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        foreach (var ofEntry in context.Creatures.Where(c => !c.IsSummon && !c.IsPassenger).GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var template = await database.GetCreatureTemplateAddon(ofEntry.Key);
            if (await LooksOf(ofEntry, template) is not { Count: > 0 } looks)
                continue;

            var spawnCount = context.CreatureSpawns[ofEntry.Key].Count;
            if (CommonOfEntry(looks, spawnCount) is { } common)
            {
                if (common.Any)
                    result.Add(ToCandidate(new AddonRow(ofEntry.Key, true, template != null, template), looks[0].State, common, [.. looks.Select(l => l.Unit)],
                        looks.Count > 1 ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                        spawnCount <= 1 ? "The entry has a single spawn" : $"The same for all {looks.Count} seen spawns ({spawnCount} in the database)"));
            }
            else
                AddSpawns(looks, template, spawnCount, result);
        }
    }

    private async Task<List<Look>> LooksOf(IGrouping<uint, SniffedObject> ofEntry, IBaseCreatureAddon? template)
    {
        var looks = new List<Look>();
        foreach (var unit in ofEntry)
        {
            if (unit.Sightings.Select(s => s.Info.State).FirstOrDefault(s => s != null) is not { StandState: not StandStateDead } state)
                continue;
            var own = unit.DatabaseCreature is { } spawn ? await database.GetCreatureAddon(ofEntry.Key, spawn.Guid) : null;
            looks.Add(new Look(unit, state, own, Compare(state, own ?? template)));
        }
        return looks;
    }

    /// <returns>null = the spawns look different, or it is not known that all do the same</returns>
    private static Difference? CommonOfEntry(List<Look> looks, int spawnCount)
    {
        if (looks.Exists(l => l.Own != null))
            return null;
        // one spawn is the entry. A script gives random looks to some creatures: only what it had each time belongs to it
        if (spawnCount <= 1)
            return looks.Select(l => l.Difference).Aggregate(Common);
        return looks.Count > 1 && looks.TrueForAll(l => l.Difference == looks[0].Difference) ? looks[0].Difference : null;
    }

    private void AddSpawns(List<Look> looks, IBaseCreatureAddon? template, int spawnCount, List<SniffCandidate> result)
    {
        // some spawns fly and some don't: they were only seen in the middle of a flight
        bool someFly = looks.Select(l => l.State.AnimTier).Distinct().Count() > 1;
        // what is written for a spawn is used by each creature which appears there
        foreach (var ofSpawn in looks.Where(l => l.Unit.DatabaseCreature is not (null or ChosenCreature)).GroupBy(l => l.Unit.DatabaseCreature!.Guid))
        {
            // a script gives random looks to some creatures: only what the spawn had each time belongs to it
            var difference = ofSpawn.Select(l => l.Difference).Aggregate(Common);
            if (someFly)
                difference = difference with { AnimTier = null };
            if (!difference.Any)
                continue;
            var first = ofSpawn.First();
            result.Add(ToCandidate(new AddonRow(ofSpawn.Key, false, first.Own != null, first.Own ?? template), first.State, difference, [first.Unit], ExtractionConfidence.Medium,
                looks.Count > 1 ? "Other spawns of the entry look different" : $"Only 1 of {spawnCount} spawns was seen"));
        }
    }

    private SniffCandidate ToCandidate(AddonRow row, SniffCreatureState state, Difference difference, List<SniffedObject> units, ExtractionConfidence confidence, string note)
    {
        var unit = units[0];
        var notes = new List<string> { note };
        if (difference.Auras.Length > 0)
            notes.Add("Check that the auras are not given by a script, a spell of the creature or a quest: " + string.Join(", ",
                difference.Auras.Split(' ').Select(a => spells.Named(uint.Parse(a)))));
        bool isNew = !row.Exists && row.Current == null;
        var update = new CreatureAddonUpdate
        {
            Key = row.Key, IsTemplate = row.IsTemplate, RowExists = row.Exists, Current = row.Current,
            Mount = difference.Mount, StandState = difference.StandState, AnimTier = difference.AnimTier, VisFlags = difference.VisFlags, Emote = difference.Emote,
            // the core reads these from the row as soon as there is one, instead of its defaults
            Sheath = isNew ? state.Sheath : difference.Sheath,
            PvP = isNew && (columns & CreatureAddonColumns.PvP) != 0 ? state.PvP : null,
            Auras = difference.Auras.Length > 0 ? Merge(row.Current?.Auras, difference.Auras) : null,
            Comment = $"{unit.Name} ({unit.Entry})"
        };
        return new SniffCandidate
        {
            Id = row.IsTemplate ? $"addon:entry:{row.Key}" : $"addon:{row.Key}", Kind = Kind, Entry = unit.Entry, DatabaseGuid = row.IsTemplate ? null : row.Key,
            SniffGuids = units.Select(u => u.GuidString).Take(SniffCandidate.MaxGuids).ToList(), Packets = [state.Packet], Notes = notes, Confidence = confidence,
            Title = $"{unit.Name} ({unit.Entry}){(row.IsTemplate ? "" : $" guid {row.Key}")}: {Describe(difference)}",
            Details = new { difference.Mount, difference.StandState, difference.AnimTier, difference.VisFlags, difference.Sheath, difference.Emote, auras = difference.Auras },
            CreateQuery = _ => Task.FromResult<IQuery?>(addons.TryUpdate(update))
        };
    }

    public static Difference Common(Difference a, Difference b)
    {
        T? Same<T>(T? x, T? y) where T : struct, IEquatable<T> => x.HasValue && y.HasValue && x.Value.Equals(y.Value) ? x : null;

        return new Difference(Same(a.Mount, b.Mount), Same(a.StandState, b.StandState), Same(a.AnimTier, b.AnimTier), Same(a.VisFlags, b.VisFlags),
            Same(a.Sheath, b.Sheath), Same(a.Emote, b.Emote), string.Join(' ', a.Auras.Split(' ').Intersect(b.Auras.Split(' '))));
    }

    private Difference Compare(SniffCreatureState state, IBaseCreatureAddon? addon)
    {
        T? Changed<T>(T sniffed, T? current) where T : struct, IEquatable<T> => sniffed.Equals(current ?? default) ? null : sniffed;

        var known = addon.AuraSpells();
        var missing = state.Auras.Where(a => !known.Contains(a) && spells.Exists(a) && !IsTemporary(a)).Order();
        return new Difference(
            Changed(state.Mount, addon?.Mount),
            Changed(state.StandState, addon?.StandState),
            (columns & CreatureAddonColumns.AnimTier) != 0 ? Changed(state.AnimTier, addon?.AnimTier) : null,
            (columns & CreatureAddonColumns.VisFlags) != 0 ? Changed(state.VisFlags, addon?.VisFlags) : null,
            // melee is what the core sets without an addon
            state.Sheath == 1 ? null : Changed(state.Sheath, addon?.Sheath),
            Changed(state.Emote, addon?.Emote),
            string.Join(' ', missing));
    }

    private bool IsTemporary(uint spell) => spells.GetSpellDuration(spell) is { } duration && duration > TimeSpan.Zero && duration < TimeSpan.FromDays(1);

    private static string Merge(string? current, string added) =>
        string.IsNullOrWhiteSpace(current) ? added : added.Length == 0 ? current : current.Trim() + " " + added;

    private string Describe(Difference diff)
    {
        var parts = new List<string>();
        if (diff.Emote.HasValue) parts.Add("emote " + parameters.Named("EmoteParameter", diff.Emote.Value));
        if (diff.StandState.HasValue) parts.Add("stand state " + parameters.Named("StandStateParameter", diff.StandState.Value));
        if (diff.Mount.HasValue) parts.Add($"mount {diff.Mount}");
        if (diff.Sheath.HasValue) parts.Add("sheath " + parameters.Named("SheathStateParameter", diff.Sheath.Value));
        if (diff.AnimTier.HasValue) parts.Add("anim tier " + parameters.Named("AnimTierParameter", diff.AnimTier.Value));
        if (diff.VisFlags.HasValue) parts.Add($"vis flags {diff.VisFlags}");
        if (diff.Auras.Length > 0) parts.Add("auras " + string.Join(", ", diff.Auras.Split(' ').Select(a => spells.Named(uint.Parse(a)))));
        return string.Join(", ", parts);
    }
}
