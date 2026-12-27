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

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        foreach (var entryGroup in context.Creatures.Where(c => !c.IsSummon && !c.IsPassenger).GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var entry = entryGroup.Key;
            var seen = entryGroup.Select(c => (unit: c, state: c.Sightings.Select(s => s.info.State).FirstOrDefault(s => s != null)))
                .Where(c => c.state != null && c.state.StandState != StandStateDead).ToList();
            if (seen.Count == 0)
                continue;

            var template = await database.GetCreatureTemplateAddon(entry);
            var differences = new List<(SniffedObject unit, SniffCreatureState state, ICreatureAddon? own, Difference diff)>();
            foreach (var (unit, state) in seen)
            {
                var own = unit.DatabaseCreature is { } spawn ? await database.GetCreatureAddon(entry, spawn.Guid) : null;
                differences.Add((unit, state!, own, Compare(state!, (IBaseCreatureAddon?)own ?? template)));
            }

            var first = differences[0].diff;
            var spawnCount = context.CreatureSpawns[entry].Count;
            // one spawn is the entry. A script gives random looks to some creatures: only what it had each time belongs to it
            if (spawnCount <= 1 && differences.Count > 1 && differences.All(d => d.own == null))
            {
                first = differences.Select(d => d.diff).Aggregate(Common);
                differences = differences.Select(d => (d.unit, d.state, d.own, first)).ToList();
            }
            bool same = differences.All(d => d.own == null && d.diff == first) && (differences.Count > 1 || spawnCount <= 1);
            if (same)
            {
                if (first.Any)
                    Add(entry, true, template != null, template, differences[0].state, first, differences.Select(d => d.unit).ToList(),
                        differences.Count > 1 ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                        spawnCount <= 1 ? "The entry has a single spawn" : $"The same for all {differences.Count} seen spawns ({spawnCount} in the database)");
                continue;
            }

            // some spawns fly and some don't: they were only seen in the middle of a flight
            if (differences.Select(d => d.state.AnimTier).Distinct().Count() > 1)
                differences = differences.Select(d => (d.unit, d.state, d.own, d.diff with { AnimTier = null })).ToList();

            foreach (var respawns in differences.Where(d => d.unit.DatabaseCreature != null).GroupBy(d => d.unit.DatabaseCreature!.Guid))
            {
                // a script gives random looks to some creatures: only what the spawn had each time belongs to it
                var diff = respawns.Select(d => d.diff).Aggregate(Common);
                if (!diff.Any)
                    continue;
                var (unit, state, own, _) = respawns.First();
                Add(unit.DatabaseCreature!.Guid, false, own != null, (IBaseCreatureAddon?)own ?? template, state, diff,
                    new List<SniffedObject> { unit }, ExtractionConfidence.Medium,
                    differences.Count > 1 ? "Other spawns of the entry look different" : $"Only 1 of {spawnCount} spawns was seen");
            }
        }

        void Add(uint key, bool isTemplate, bool rowExists, IBaseCreatureAddon? current, SniffCreatureState state, Difference diff,
            List<SniffedObject> units, ExtractionConfidence confidence, string note)
        {
            var unit = units[0];
            var notes = new List<string> { note };
            var auras = Merge(current?.Auras, diff.Auras);
            if (diff.Auras.Length > 0)
                notes.Add("Check that the auras are not given by a script, a spell of the creature or a quest: " + string.Join(", ",
                    diff.Auras.Split(' ').Select(a => spells.Named(uint.Parse(a)))));
            bool newRow = !rowExists && current == null;
            var update = new CreatureAddonUpdate
            {
                Key = key, IsTemplate = isTemplate, RowExists = rowExists, Current = current,
                Mount = diff.Mount, StandState = diff.StandState, AnimTier = diff.AnimTier, VisFlags = diff.VisFlags, Emote = diff.Emote,
                // the core reads these from the row as soon as there is one, instead of its defaults
                Sheath = newRow ? state.Sheath : diff.Sheath,
                PvP = newRow && (columns & CreatureAddonColumns.PvP) != 0 ? state.PvP : null,
                Auras = diff.Auras.Length > 0 ? auras : null,
                Comment = $"{unit.Name} ({unit.Entry})"
            };
            result.Add(new SniffCandidate
            {
                Id = isTemplate ? $"addon:entry:{key}" : $"addon:{key}", Kind = Kind, Entry = unit.Entry, DatabaseGuid = isTemplate ? null : key,
                SniffGuids = units.Select(u => u.GuidString).Take(20).ToList(), Packets = new List<int> { state.Packet }, Notes = notes, Confidence = confidence,
                Title = $"{unit.Name} ({unit.Entry}){(isTemplate ? "" : $" guid {key}")}: {Describe(diff)}",
                Details = new { diff.Mount, diff.StandState, diff.AnimTier, diff.VisFlags, diff.Sheath, diff.Emote, auras = diff.Auras },
                CreateQuery = _ => Task.FromResult<IQuery?>(addons.TryUpdate(update))
            });
        }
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

        var known = (addon?.Auras ?? "").Split(' ', StringSplitOptions.RemoveEmptyEntries).ToHashSet();
        var missing = state.Auras.Where(a => !known.Contains(a.ToString()) && spells.Exists(a) && !IsTemporary(a)).Order();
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
