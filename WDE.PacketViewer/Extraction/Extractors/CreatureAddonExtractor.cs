using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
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
    private readonly CombatObserver observer;
    private readonly ISniffScriptReader? scripts;

    public CreatureAddonExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IParameterFactory parameters,
        IQueryGenerator<CreatureAddonUpdate> addons, IEnumerable<ICreatureAddonSchemaInfoProvider> schema, IEnumerable<ISniffScriptReader> scripts)
    {
        this.database = database;
        this.spells = spells;
        this.parameters = parameters;
        this.addons = addons;
        observer = new CombatObserver(database, spells);
        this.scripts = scripts.FirstOrDefault();
        columns = schema.Aggregate(CreatureAddonColumns.None, (all, s) => all | s.Columns);
    }

    public string Kind => "addon";
    public string Description => "Emote state, stand state, mount and permanent auras missing in creature_addon / creature_template_addon";

    public sealed record Difference(uint? Mount, byte? StandState, byte? AnimTier, byte? VisFlags, byte? Sheath, uint? Emote, string Auras)
    {
        public Difference WithAuras(IReadOnlyList<SpawnSpell> added) => added.Count == 0 ? this
            : this with { Auras = string.Join(' ', AuraSpells.Concat(added.Select(a => a.Spell)).Order()) };

        public IEnumerable<uint> AuraSpells => Auras.Split(' ', StringSplitOptions.RemoveEmptyEntries).Select(uint.Parse);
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
    /// <param name="LeftOut">auras which it has now and must not have. null = none</param>
    private readonly record struct AddonRow(uint Key, bool IsTemplate, bool Exists, IBaseCreatureAddon? Current, IReadOnlyList<uint>? LeftOut = null)
    {
        /// <summary>All auras of the changed row, null = they stay as they are.</summary>
        public string? AurasWith(string added) => (added, LeftOut) switch
        {
            ({ Length: 0 }, not { Count: > 0 }) => null,
            (_, { Count: > 0 } leftOut) => string.Join(' ', Current.AuraSpells().Except(leftOut).Concat(CreatureAddonExtensions.AuraSpells(added))),
            _ => string.IsNullOrWhiteSpace(Current?.Auras) ? added : Current.Auras.Trim() + " " + added
        };
    }

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var seenAuras = context.Creatures.SelectMany(c => c.Sightings).Select(s => s.Info.State).OfType<SniffCreatureState>().SelectMany(s => s.Auras).ToHashSet();
        var castAtSpawn = context.CombatRecordsOf(observer, token).ToDictionary(r => r.Entry, r => r.SpawnSpells.Values.Where(s => s.Kind == SpawnSpellKind.Aura).ToList());
        foreach (var ofEntry in context.Creatures.GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var template = await database.GetCreatureTemplateAddon(ofEntry.Key);
            var looks = await LooksOf(ofEntry.Where(c => !c.IsSummon && !c.IsPassenger), template);
            var spawnCount = context.CreatureSpawns[ofEntry.Key].Count;
            var common = looks.Count > 0 && CommonOfEntry(looks, spawnCount) is { } ofAll && !IsOfFewCorpses(ofAll, looks, spawnCount) ? ofAll : null;
            // (a script can cast them already)
            var castAlways = context.IncludeExisting || !HasScript(ofEntry.Key) ? MissingOf(castAtSpawn.GetValueOrDefault(ofEntry.Key), template, common) : [];

            if (common is { Any: true })
                result.Add(ToCandidate(new AddonRow(ofEntry.Key, true, template != null, template), looks[0].State, common.WithAuras(castAlways), [.. looks.Select(l => l.Unit)],
                    looks.Count > 1 ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                    spawnCount <= 1 ? "The entry has a single spawn" : $"The same for all {looks.Count} seen spawns ({spawnCount} in the database)", NoteOf(castAlways)));
            else if (common == null && SharedBy(looks) is { } shared && !IsOfFewCorpses(shared, looks, spawnCount) && looks.Exists(l => UsesEntry(l, shared)))
            {
                result.Add(ToCandidate(new AddonRow(ofEntry.Key, true, template != null, template), looks[0].State, shared.WithAuras(castAlways), [.. looks.Select(l => l.Unit)],
                    ExtractionConfidence.Medium, $"All {looks.Count} seen spawns have it ({spawnCount} in the database), the rest of their look differs", NoteOf(castAlways)));
                AddSpawns(looks.Where(l => !UsesEntry(l, shared)).ToList(), template, spawnCount, result, seenAuras, shared);
            }
            else
            {
                if (common == null && looks.Count > 0)
                    AddSpawns(looks, template, spawnCount, result, seenAuras);
                if (castAlways.Count > 0)
                    result.Add(OfSpawns([.. ofEntry], template, castAlways));
            }
        }
    }

    /// <summary>What creatures always cast on themselves when they spawn, and neither the database nor their common look has.</summary>
    private static IReadOnlyList<SpawnSpell> MissingOf(List<SpawnSpell>? castAtSpawn, IBaseCreatureAddon? template, Difference? common)
    {
        if (castAtSpawn is not { Count: > 0 })
            return [];
        var known = template.AuraSpells();
        known.UnionWith(CreatureAddonExtensions.AuraSpells(common?.Auras));
        return castAtSpawn.Where(a => !known.Contains(a.Spell)).ToList();
    }

    /// <returns>null = there are none</returns>
    private string? NoteOf(IReadOnlyList<SpawnSpell> castAlways) => castAlways.Count == 0 ? null
        : $"Cast on itself each time when it spawned ({castAlways.Max(a => a.Times)} times), and never ends: {string.Join(", ", castAlways.Select(a => spells.Named(a.Spell)))}";

    /// <summary>What the core sets without an addon.</summary>
    private const byte SheathMelee = 1;

    /// <summary>Nothing but the auras is common to the creatures of the entry, or they were only seen when they spawned.</summary>
    private SniffCandidate OfSpawns(List<SniffedObject> units, IBaseCreatureAddon? template, IReadOnlyList<SpawnSpell> auras)
    {
        var state = new SniffCreatureState { Packet = units[0].First.FirstPacket, Sheath = SheathMelee };
        return ToCandidate(new AddonRow(units[0].Entry, true, template != null, template), state, NoDifference.WithAuras(auras), units,
            units.Exists(u => u.First.SummonedByPlayer) ? ExtractionConfidence.Low : ExtractionConfidence.Medium, NoteOf(auras));
    }

    private bool HasScript(uint entry) => database.GetCachedCreatureTemplate(entry) is { } creature && (!string.IsNullOrEmpty(creature.AIName) || !string.IsNullOrEmpty(creature.ScriptName));

    private static readonly Difference NoDifference = new(null, null, null, null, null, null, "");

    private async Task<List<Look>> LooksOf(IEnumerable<SniffedObject> units, IBaseCreatureAddon? template)
    {
        var looks = new List<Look>();
        IReadOnlySet<uint>? ofScript = null;
        foreach (var unit in units)
        {
            if (unit.Sightings.Select(s => s.Info.State).FirstOrDefault(s => s != null) is not { StandState: not StandStateDead } state)
                continue;
            var own = unit.DatabaseCreature is { } spawn ? await database.GetCreatureAddon(unit.Entry, spawn.Guid) : null;
            if (state.Auras.Count > 0)
                ofScript ??= await CastsOfScript(unit.Entry);
            looks.Add(new Look(unit, state, own, Compare(state, own ?? template, ofScript)));
        }
        return looks;
    }

    /// <summary>What the script of the creature casts itself: such an aura is no part of its look.</summary>
    private async Task<IReadOnlySet<uint>> CastsOfScript(uint entry) =>
        scripts != null && HasScript(entry) ? (await scripts.ReadCreature(entry, entry, ScriptDrafts.None)).AllCasts.ToHashSet() : ImmutableHashSet<uint>.Empty;

    /// <summary>They play dead, and most spawns were not seen: the others can be alive.</summary>
    private bool IsOfFewCorpses(Difference look, List<Look> looks, int spawnCount) => looks.DistinctBy(l => l.Unit.DatabaseGuid).Count() * 2 < spawnCount && look.AuraSpells.Any(spells.CanBeFeignDeath);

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

    /// <summary>With fewer it can be a coincidence.</summary>
    private const int MinSharing = 3;

    /// <summary>What all have though they look different: the row of the entry can hold it for all which have no row of their own.</summary>
    /// <returns>null = nothing</returns>
    public static Difference? SharedBy(IReadOnlyCollection<Difference> looks) => looks.Count >= MinSharing && looks.Aggregate(Common) is { Any: true } shared ? shared : null;

    /// <summary>It needs no row of its own when the entry has what all share.</summary>
    private static bool UsesEntry(Look look, Difference shared) => look.Own == null && look.Difference == shared;

    private static Difference? SharedBy(List<Look> looks) => looks.DistinctBy(l => l.Unit.DatabaseGuid).Count() >= MinSharing ? SharedBy([.. looks.Select(l => l.Difference)]) : null;

    private void AddSpawns(List<Look> looks, IBaseCreatureAddon? template, int spawnCount, List<SniffCandidate> result, IReadOnlySet<uint> seenAuras, Difference? shared = null)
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
            var notOfSpawn = first.Own != null ? [] : AurasOfOthers(template, [.. ofSpawn], seenAuras);
            result.Add(ToCandidate(new AddonRow(ofSpawn.Key, false, first.Own != null, first.Own ?? template, notOfSpawn), first.State, difference, [first.Unit], ExtractionConfidence.Medium,
                looks.Count > 1 || shared != null ? "Other spawns of the entry look different" : $"Only 1 of {spawnCount} spawns was seen",
                shared != null ? "Its own row replaces the one of the entry, so it repeats what all of them have" : null,
                notOfSpawn.Count > 0 ? $"The entry has {spells.Named(notOfSpawn)}, but the spawn did not: its own row is without" : null));
        }
    }

    /// <summary>Auras of the entry which the spawn never had. The same creature can stand at several places, each for another step of a quest.</summary>
    /// <param name="template">of the entry</param>
    /// <param name="looks">of the spawn</param>
    /// <param name="seenAuras">the server tells the client of these, others can be there without being seen</param>
    private IReadOnlyList<uint> AurasOfOthers(IBaseCreatureAddon? template, IReadOnlyList<Look> looks, IReadOnlySet<uint> seenAuras)
    {
        bool isHidden = looks.Any(l => l.State.Auras.Exists(IsInvisibility));
        return [.. template.AuraSpells().Where(a => !looks.Any(l => l.State.Auras.Contains(a)) && (seenAuras.Contains(a) || isHidden && IsInvisibility(a))).Order()];
    }

    private bool IsInvisibility(uint aura) => spells.HasAura(aura, type => type == SpellAuraType.ModInvisibility);

    private SniffCandidate ToCandidate(AddonRow row, SniffCreatureState state, Difference difference, List<SniffedObject> units, ExtractionConfidence confidence, params ReadOnlySpan<string?> reasons)
    {
        var unit = units[0];
        var notes = new List<string>();
        foreach (var reason in reasons)
            if (reason != null)
                notes.Add(reason);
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
            Auras = row.AurasWith(difference.Auras),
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

    private Difference Compare(SniffCreatureState state, IBaseCreatureAddon? addon, IReadOnlySet<uint>? ofScript)
    {
        T? Changed<T>(T sniffed, T? current) where T : struct, IEquatable<T> => sniffed.Equals(current ?? default) ? null : sniffed;

        var known = addon.AuraSpells();
        var missing = state.Auras.Where(a => !known.Contains(a) && ofScript?.Contains(a) != true && spells.Exists(a) && !IsTemporary(a)).Order();
        var ofAuras = VisFlagsOfAuras(known.Union(state.Auras));
        return new Difference(
            Changed(state.Mount, addon?.Mount),
            Changed(state.StandState, addon?.StandState),
            (columns & CreatureAddonColumns.AnimTier) != 0 ? Changed(state.AnimTier, addon?.AnimTier) : null,
            (columns & CreatureAddonColumns.VisFlags) != 0 ? Changed((byte)(state.VisFlags & ~ofAuras), (byte)((addon?.VisFlags ?? 0) & ~ofAuras)) : null,
            // melee is what the core sets without an addon
            state.Sheath == SheathMelee ? null : Changed(state.Sheath, addon?.Sheath),
            Changed(state.Emote, addon?.Emote),
            string.Join(' ', missing));
    }

    private const byte VisFlagInvisible = 1, VisFlagStealth = 2, VisFlagUntrackable = 4;

    /// <summary>The auras set these flags on their own.</summary>
    private int VisFlagsOfAuras(IEnumerable<uint> auras)
    {
        int flags = 0;
        foreach (var aura in auras)
            for (int i = 0, count = spells.Exists(aura) ? spells.GetSpellEffectsCount(aura) : 0; i < count; ++i)
                flags |= spells.GetSpellAuraType(aura, i) switch
                {
                    SpellAuraType.ModInvisibility => VisFlagInvisible,
                    SpellAuraType.ModStealth => VisFlagStealth,
                    SpellAuraType.Untrackable => VisFlagUntrackable,
                    _ => 0
                };
        return flags;
    }

    private bool IsTemporary(uint spell) => spells.GetSpellDuration(spell) is { } duration && duration > TimeSpan.Zero && duration < TimeSpan.FromDays(1);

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
