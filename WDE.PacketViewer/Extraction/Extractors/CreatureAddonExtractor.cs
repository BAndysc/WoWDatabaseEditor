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

    public CreatureAddonExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IQueryGenerator<CreatureAddonUpdate> addons, CreatureLookReader lookReader)
    {
        this.database = database;
        this.spells = spells;
        this.addons = addons;
        observer = new CombatObserver(database, spells);
        this.lookReader = lookReader;
    }

    public string Kind => "addon";
    public string Description => "Emote state, stand state, mount and permanent auras missing in creature_addon / creature_template_addon";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var castAtSpawn = context.CombatRecordsOf(observer, token).ToDictionary(r => r.Entry, r => r.SpawnSpells.Values.Where(s => s.Kind == SpawnSpellKind.Aura).ToList());
        foreach (var ofEntry in context.Creatures.GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var template = await database.GetCreatureTemplateAddon(ofEntry.Key);
            var looks = await lookReader.LooksOf(ofEntry.Where(c => !c.IsSummon && !c.IsPassenger), template);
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
        }
    }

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
        : $"Cast on itself each time when it spawned ({castAlways.Max(a => a.Times)} times), and never ends: {string.Join(", ", castAlways.Select(a => spells.Named(a.Spell)))}";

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
        // what is written for a spawn is used by each creature which appears there
        foreach (var ofSpawn in looks.Where(l => l.Unit.DatabaseCreature is not (null or ChosenCreature)).GroupBy(l => l.Unit.DatabaseCreature!.Guid))
        {
            // a script gives random looks to some creatures: only what the spawn had each time belongs to it
            var difference = ofSpawn.Select(l => l.Difference).Aggregate(LookDifference.Common);
            if (someFly)
                difference = difference with { AnimTier = null };
            if (!difference.Any)
                continue;
            var first = ofSpawn.First();
            var notOfSpawn = first.Own != null ? [] : lookReader.AurasOfOthers(template, [.. ofSpawn], seenAuras);
            result.Add(ToCandidate(new AddonRow(ofSpawn.Key, false, first.Own != null, first.Own ?? template, notOfSpawn), first.State, difference, [first.Unit], ExtractionConfidence.Medium,
                spawns.Count == 1 ? first.Own != null ? "The entry has a single spawn, which has a row of its own" : "The entry has a single spawn" : looks.Count == 1 && shared == null ? $"Only 1 of {spawns.Count} spawns was seen" : allSame ? $"All {looks.Count} seen spawns have it, but the database has {spawns.Count}: the others can be different"
                    : "Other spawns of the entry look different",
                shared != null ? "Its own row replaces the one of the entry, so it repeats what all of them have" : null,
                notOfSpawn.Count > 0 ? $"The entry has {spells.Named(notOfSpawn)}, but the spawn did not: its own row is without" : null));
        }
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
        var update = lookReader.UpdateOf(row, state, difference, $"{unit.Name} ({unit.Entry})");
        return new SniffCandidate
        {
            Id = row.IsTemplate ? $"addon:entry:{row.Key}" : $"addon:{row.Key}", Kind = Kind, Entry = unit.Entry, DatabaseGuid = row.IsTemplate ? null : row.Key,
            SniffGuids = units.Select(u => u.GuidString).Take(SniffCandidate.MaxGuids).ToList(), Packets = [state.Packet], Notes = notes, Confidence = confidence,
            Title = $"{unit.Name} ({unit.Entry}){(row.IsTemplate ? "" : $" guid {row.Key}")}: {lookReader.Describe(difference)}",
            Details = new { difference.Mount, difference.StandState, difference.AnimTier, difference.VisFlags, difference.Sheath, difference.Emote, auras = difference.Auras },
            CreateQuery = _ => Task.FromResult<IQuery?>(addons.TryUpdate(update))
        };
    }
}
