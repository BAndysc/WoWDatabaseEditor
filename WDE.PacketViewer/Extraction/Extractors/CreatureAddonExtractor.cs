using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Looks;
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
    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly IQueryGenerator<CreatureAddonUpdate> addons;
    private readonly CombatObserver observer;
    private readonly CreatureLookReader lookReader;
    private readonly InvisibilityDetection invisibility;
    private readonly SpellTargetCheck spellTargets;
    private readonly ISniffScriptReader? scripts;

    public CreatureAddonExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IQueryGenerator<CreatureAddonUpdate> addons, CreatureLookReader lookReader, InvisibilityDetection invisibility,
        SpellTargetCheck spellTargets, IEnumerable<ISniffScriptReader> scripts)
    {
        this.scripts = scripts.FirstOrDefault();
        this.database = database;
        this.spells = spells;
        this.addons = addons;
        observer = new CombatObserver(database, spells);
        this.lookReader = lookReader;
        this.invisibility = invisibility;
        this.spellTargets = spellTargets;
    }

    public string Kind => "addon";
    public string Description => "Emote state, stand state, mount and permanent auras missing in creature_addon / creature_template_addon";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var castAtSpawn = context.CombatRecordsOf(observer, token).ToDictionary(r => r.Entry, r => r.SpawnSpells.Values.Where(s => s.Kind == SpawnSpellKind.Aura).Concat(r.AurasOfEachSpawn(spells)).ToList());
        foreach (var ofEntry in context.Creatures.GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var first = result.Count;
            var template = await context.Addons.OfEntry(ofEntry.Key);
            var looks = await lookReader.LooksOf(ofEntry.Where(c => !c.IsSummon && !c.IsPassenger && !context.Arrivals.Contains(c)), template, context);
            var spawns = context.CreatureSpawns[ofEntry.Key];
            var spawnCount = spawns.Count;
            var common = lookReader.CommonOfEntry(looks, spawns);
            // (a script can cast them already)
            var castAlways = context.IncludeExisting || !lookReader.HasScript(ofEntry.Key) ? MissingOf(castAtSpawn.GetValueOrDefault(ofEntry.Key), template, common) : [];

            if (common is { Any: true })
                result.Add(ToCandidate(new AddonRow(ofEntry.Key, true, template != null, template), looks[0].State, common.WithAuras(castAlways), [.. looks.Select(l => l.Unit)],
                    looks.Count > 1 ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                    spawnCount switch
                    {
                        0 => "The entry has no spawn yet",
                        1 => "The entry has a single spawn",
                        _ => $"The same for all {looks.Count} seen spawns ({spawnCount} in the database)"
                    }, NoteOf(castAlways)));
            else if (common == null && lookReader.SharedOfEntry(looks, spawns) is { } shared && looks.Exists(l => UsesEntry(l, shared)))
            {
                result.Add(ToCandidate(new AddonRow(ofEntry.Key, true, template != null, template), looks[0].State, shared.WithAuras(castAlways), [.. looks.Select(l => l.Unit)],
                    ExtractionConfidence.Medium, $"All {looks.Count} seen spawns have it ({spawnCount} in the database), the rest of their look differs", NoteOf(castAlways)));
                AddSpawns(looks.Where(l => !UsesEntry(l, shared)).ToList(), template, spawns, result, context.SeenAuras, shared);
            }
            else
            {
                if (common == null && looks.Count > 0)
                    AddSpawns(looks, template, spawns, result, context.SeenAuras);
                if (castAlways.Count > 0)
                    result.Add(OfSpawns([.. ofEntry], template, castAlways));
            }
            for (int i = first; i < result.Count; ++i)
                if (result[i].Details is AddonDetails { Auras.Length: > 0 } details)
                {
                    await AddDoubts(result[i], context, ofEntry, CreatureAddonExtensions.AuraSpells(details.Auras));
                    if (result[i].DatabaseGuid == null && looks.Count >= EnoughLooks && template.AuraSpells().Where(aura => !looks.Exists(l => l.State.Auras.Contains(aura))).Order().ToList() is { Count: > 0 } unseen)
                        result[i].Notes.Add($"The database gives it {spells.Named(unseen)} as well, and none of the {looks.Count} seen ones had it: take it out when the new one stands for it (some auras are never told to the client)");
                }
        }
    }

    /// <summary>With fewer the aura can have been gone by chance.</summary>
    private const int EnoughLooks = 3;

    /// <param name="candidate">which gives the auras</param>
    /// <param name="context">the sniffs</param>
    /// <param name="ofEntry">all creatures of the entry</param>
    /// <param name="auras">the new ones</param>
    private async Task AddDoubts(SniffCandidate candidate, SniffExtractionContext context, IGrouping<uint, SniffedObject> ofEntry, HashSet<uint> auras)
    {
        if (await spellTargets.NotesOfAuras(auras) is { Count: > 0 } withoutTargets)
        {
            if (candidate.Confidence == ExtractionConfidence.High)
                candidate.Confidence = ExtractionConfidence.Medium;
            candidate.Notes.InsertRange(0, withoutTargets);
        }
        if (auras.Where(a => spells.HasAura(a, type => type == SpellAuraType.PeriodicDummy)).ToList() is { Count: > 0 } forScripts)
            candidate.Notes.Add($"{spells.Named(forScripts)} does something again and again which only a script of the core knows: without one it is only to be seen, and what the creature casts because of it needs a timer");
        if (scripts != null && auras.SelectMany(spells.TriggeredSpells).ToHashSet() is { Count: > 0 } triggered && lookReader.HasScript(ofEntry.Key)
            && (await scripts.ReadCreature(ofEntry.Key, ofEntry.Key, ScriptDrafts.None)).Casts.Select(c => c.Spell).Where(triggered.Contains).Distinct().ToList() is { Count: > 0 } twice)
            candidate.Notes.Insert(0, $"The script of the creature casts {spells.Named(twice)}, which the aura casts as well: with both it comes twice, remove it from the script");
        if (await invisibility.DoubtOf(context.Sniffs, ofEntry, auras) is { } doubt)
        {
            candidate.Confidence = ExtractionConfidence.Low;
            candidate.Notes.Insert(0, doubt);
        }
    }

    /// <summary>For the reader of the suggestion.</summary>
    public sealed record AddonDetails(uint? Mount, byte? StandState, byte? AnimTier, byte? VisFlags, byte? Sheath, uint? Emote, string Auras);

    /// <summary>What creatures always cast on themselves when they spawn, and neither the database nor their common look has.</summary>
    private static IReadOnlyList<SpawnSpell> MissingOf(List<SpawnSpell>? castAtSpawn, IBaseCreatureAddon? template, LookDifference? common)
    {
        if (castAtSpawn is not { Count: > 0 })
            return [];
        var known = template.AuraSpells();
        known.UnionWith(CreatureAddonExtensions.AuraSpells(common?.Auras));
        return castAtSpawn.Where(a => !known.Contains(a.Spell)).ToList();
    }

    /// <returns>null = there are none</returns>
    private string? NoteOf(IReadOnlyList<SpawnSpell> castAlways) => castAlways.Count == 0 ? null
        : $"It gets it each time when it spawns ({castAlways.Max(a => a.Times)} times), and never ends: {string.Join(", ", castAlways.Select(a => spells.Named(a.Spell)))}";

    /// <summary>Nothing but the auras is common to the creatures of the entry, or they were only seen when they spawned.</summary>
    private SniffCandidate OfSpawns(List<SniffedObject> units, IBaseCreatureAddon? template, IReadOnlyList<SpawnSpell> auras)
    {
        var state = new SniffCreatureState { Packet = units[0].First.FirstPacket, Sheath = CreatureLookReader.SheathMelee };
        return ToCandidate(new AddonRow(units[0].Entry, true, template != null, template), state, LookDifference.None.WithAuras(auras), units,
            units.Exists(u => u.First.SummonedByPlayer) ? ExtractionConfidence.Low : ExtractionConfidence.Medium, NoteOf(auras));
    }

    /// <summary>It needs no row of its own when the entry has what all share.</summary>
    private static bool UsesEntry(CreatureLook look, LookDifference shared) => look.Own == null && look.Difference == shared;

    private void AddSpawns(List<CreatureLook> looks, IBaseCreatureAddon? template, IReadOnlyList<ICreature> spawns, List<SniffCandidate> result, IReadOnlySet<uint> seenAuras, LookDifference? shared = null)
    {
        // some spawns fly and some don't: they were only seen in the middle of a flight
        bool someFly = looks.Select(l => l.State.AnimTier).Distinct().Count() > 1;
        bool allSame = shared == null && looks.TrueForAll(l => l.Own == null && l.Difference == looks[0].Difference);
        bool areRandom = CreatureLook.AreRandom(looks);
        var changes = new List<SpawnChange>();
        // what is written for a spawn is used by each creature which appears there
        foreach (var ofSpawn in looks.Where(l => l.Unit.DatabaseCreature is not (null or ChosenCreature)).GroupBy(l => l.Unit.DatabaseCreature!.Guid))
        {
            // a script gives random looks to some creatures: only what the spawn had each time belongs to it
            if (areRandom && ofSpawn.Take(2).Count() == 1)
                continue;
            var difference = ofSpawn.Select(l => l.Difference).Aggregate(LookDifference.Common);
            // (one which circles in the air for ever is not in the middle of anything)
            if (someFly && !ofSpawn.All(l => l.Unit.CirclesInTheAir))
                difference = difference with { AnimTier = null };
            if (!difference.Any)
                continue;
            var first = ofSpawn.First();
            var notOfSpawn = first.Own != null ? [] : lookReader.AurasOfOthers(template, [.. ofSpawn], seenAuras);
            changes.Add(new SpawnChange(new AddonRow(ofSpawn.Key, false, first.Own != null, first.Own ?? template, notOfSpawn), first, difference, notOfSpawn.Count > 0 ? spells.Named(notOfSpawn) : null));
        }

        var seen = looks.Select(l => l.Unit.DatabaseCreature?.Guid).Distinct().Count();
        foreach (var together in ManyTogether(changes.OrderBy(c => c.Row.Key), c => (c.Difference, c.LeftOut)))
            result.Add(ToCandidate(together, ReasonOf(together), SwitchNoteOf(looks, together[0].Difference),
                shared != null && together.Count == 1 ? "Its own row replaces the one of the entry, so it repeats what all of them have" : null,
                together[0].LeftOut is { } leftOut ? $"The entry has {leftOut}, but {(together.Count == 1 ? "the spawn did not: its own row is" : "these spawns did not: their own rows are")} without" : null));

        string ReasonOf(List<SpawnChange> together)
        {
            var haveRows = together.TrueForAll(c => c.Look.Own != null);
            if (spawns.Count == 1)
                return haveRows ? "The entry has a single spawn, which has a row of its own" : "The entry has a single spawn";
            if (seen == 1 && shared == null)
                return $"Only 1 of {spawns.Count} spawns was seen";
            if (allSame)
                return $"All {looks.Count} seen spawns have it, but the database has {spawns.Count}: the others can be different";
            return together.Count == 1 ? "Other spawns of the entry look different, or lack nothing"
                : $"The same for {together.Count} of the {seen} seen spawns" + (haveRows ? ". They have rows of their own, which replace the one of the entry" : ", the others look different");
        }
    }

    /// <summary>One of them only got the pose while it was watched, so rather a script gives it.</summary>
    /// <returns>null = nobody saw that</returns>
    private static string? SwitchNoteOf(List<CreatureLook> looks, LookDifference difference)
    {
        var began = looks.Count(l => difference.Emote is > 0 and var emote && l.State.Emotes.Began(emote) || difference.StandState is > 0 and var stands && l.State.StandStates.Began(stands));
        return began == 0 ? null : $"{began.Creatures()} of the entry got the pose only while in sight: rather a script switches it, and then a fixed row is not enough. See what comes before it with sniff_events";
    }

    /// <summary>Fewer can be a part of a talk.</summary>
    private const int LeastPlayedEmotes = 4;

    /// <summary>The emote state of the database can stand for the emotes which the creature plays one by one: without it and without a script it would stand still.</summary>
    /// <returns>null = they play none</returns>
    internal static string? NoteOfPlayedEmotes(IReadOnlyList<SniffedObject> units)
    {
        var times = units.Sum(u => u.Sightings.Sum(s => s.Info.EventCounts.GetValueOrDefault(SniffEventType.Emote)));
        return times < LeastPlayedEmotes ? null
            : $"It has no emote state, but it plays single emotes ({times.Times()}): without a script which plays them it only stands there afterwards. Apply it together with that script (kind '{AmbientExtractor.KindName}')";
    }

    /// <summary>So many spawns with the same change are one suggestion.</summary>
    private const int ManySpawns = 3;

    /// <summary>A line for each of a hundred spawns with the same change helps nobody. A few stay alone: each can be checked and applied.</summary>
    internal static IEnumerable<List<T>> ManyTogether<T, TKey>(IEnumerable<T> changes, Func<T, TKey> change) =>
        changes.GroupBy(change).SelectMany(same => same.Count() >= ManySpawns ? [same.ToList()] : same.Select(c => new List<T> { c }));

    /// <param name="Row">of the spawn</param>
    /// <param name="Look">how it was seen first</param>
    /// <param name="Difference">what it lacks</param>
    /// <param name="LeftOut">the auras of the entry which it doesn't have</param>
    private readonly record struct SpawnChange(AddonRow Row, CreatureLook Look, LookDifference Difference, string? LeftOut);

    private SniffCandidate ToCandidate(List<SpawnChange> spawns, params ReadOnlySpan<string?> reasons)
    {
        var first = spawns[0];
        var one = ToCandidate(first.Row, first.Look.State, first.Difference, [.. spawns.Select(s => s.Look.Unit)], ExtractionConfidence.Medium, reasons);
        if (spawns.Count == 1)
            return one;
        var unit = first.Look.Unit;
        var updates = spawns.Select(s => lookReader.UpdateOf(s.Row, s.Look.State, s.Difference, $"{unit.Name} ({unit.Entry})")).ToList();
        return new SniffCandidate
        {
            Id = $"addon:{first.Row.Key}+{spawns.Count - 1}", Kind = Kind, Entry = unit.Entry, SniffGuids = one.SniffGuids, Notes = one.Notes, Confidence = one.Confidence, Details = one.Details,
            Packets = [.. spawns.Select(s => s.Look.State.Packet).Order().Take(SniffCandidate.MaxPackets)],
            Title = $"{unit.Name} ({unit.Entry}): {lookReader.Describe(first.Difference)}, {spawns.Count} spawns",
            CreateQuery = _ => Task.FromResult<IQuery?>(QueryOf(updates))
        };
    }

    private IQuery QueryOf(List<CreatureAddonUpdate> updates)
    {
        var query = Queries.BeginTransaction(DataDatabaseType.World);
        foreach (var update in updates)
            query.Add(addons.TryUpdate(update));
        return query.Close();
    }

    private SniffCandidate ToCandidate(AddonRow row, SniffCreatureState state, LookDifference difference, List<SniffedObject> units, ExtractionConfidence confidence, params ReadOnlySpan<string?> reasons)
    {
        var unit = units[0];
        var notes = new List<string>();
        foreach (var reason in reasons)
            if (reason != null)
                notes.Add(reason);
        if (difference.Auras.Length > 0)
            notes.Add("Check that the auras are not given by a script, a spell of the creature or a quest: " + string.Join(", ",
                difference.Auras.Split(' ').Select(a => spells.Named(uint.Parse(a)))));
        if (difference.Emote == 0 && NoteOfPlayedEmotes(units) is { } played)
            notes.Add(played);
        var update = lookReader.UpdateOf(row, state, difference, $"{unit.Name} ({unit.Entry})");
        return new SniffCandidate
        {
            Id = row.IsTemplate ? $"addon:entry:{row.Key}" : $"addon:{row.Key}", Kind = Kind, Entry = unit.Entry, DatabaseGuid = row.IsTemplate ? null : row.Key,
            SniffGuids = units.Select(u => u.GuidString).Take(SniffCandidate.MaxGuids).ToList(), Packets = [state.Packet], Notes = notes, Confidence = confidence,
            Title = $"{unit.Name} ({unit.Entry}){(row.IsTemplate ? "" : $" guid {row.Key}")}: {lookReader.Describe(difference)}",
            Details = new AddonDetails(difference.Mount, difference.StandState, difference.AnimTier, difference.VisFlags, difference.Sheath, difference.Emote, difference.Auras),
            CreateQuery = _ => Task.FromResult<IQuery?>(addons.TryUpdate(update))
        };
    }
}
