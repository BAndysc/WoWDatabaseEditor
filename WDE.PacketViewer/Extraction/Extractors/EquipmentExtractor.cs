using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <param name="Items">of one set</param>
/// <param name="Count">how many creatures held it</param>
public readonly record struct HeldItems(EquipmentItems Items, int Count);

/// <summary>What creatures held in their hands in the sniff, but have not in the database.</summary>
[AutoRegister]
[SingleInstance]
public class EquipmentExtractor : ISniffCandidateExtractor
{
    private readonly ICachedDatabaseProvider database;
    private readonly IParameterFactory parameters;
    private readonly ICreatureEquipmentProvider? equipment;

    public EquipmentExtractor(ICachedDatabaseProvider database, IParameterFactory parameters, IEnumerable<ICreatureEquipmentProvider> equipment)
    {
        this.database = database;
        this.parameters = parameters;
        this.equipment = equipment.FirstOrDefault();
    }

    public string Kind => "equipment";
    public string Description => "Weapons and other things creatures hold in the sniff, but not in the database";

    /// <summary>The sets which are not known, the one most of them held first.</summary>
    public static List<HeldItems> Missing(IEnumerable<EquipmentItems> seen, IEnumerable<EquipmentItems> known)
    {
        var knownSets = known.ToHashSet();
        return seen.Where(s => !s.IsEmpty && !knownSets.Contains(s)).GroupBy(s => s)
            .Select(g => new HeldItems(g.Key, g.Count())).OrderByDescending(g => g.Count).ThenBy(g => g.Items.MainHand).ThenBy(g => g.Items.OffHand).ToList();
    }

    private Dictionary<long, SelectOption>? ItemNames => parameters.Factory("ItemParameter").Items;

    private bool Exists(uint item) => item == 0 || ItemNames is not { Count: > 0 } names || names.ContainsKey(item);

    private string Describe(EquipmentItems set) => string.Join(" + ", new[] { set.MainHand, set.OffHand, set.Ranged }.Where(i => i != 0)
        .Select(i => ItemNames is { } names && names.TryGetValue(i, out var option) ? $"{option.Name} ({i})" : i.ToString()));

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (equipment == null)
            return;
        foreach (var group in context.Creatures.Where(c => c.First.Look != null && !c.First.SummonedByPlayer).GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var entry = group.Key;
            var units = group.ToList();
            if (units.All(u => u.First.Look!.Equipment.IsEmpty) || context.PlayerSummons.NoteOf(entry, out _) != null)
                continue;
            var known = await equipment.GetSets(entry);
            var missing = Missing(units.Select(u => u.First.Look!.Equipment), known.Select(k => k.Items));
            var unknown = missing.RemoveAll(m => !Exists(m.Items.MainHand) || !Exists(m.Items.OffHand) || !Exists(m.Items.Ranged));
            // a creature can have one set only, and some of them hold it: nothing to choose the other for
            if (!equipment.HasManySets && known.Any(k => units.Any(u => u.First.Look!.Equipment == k.Items)))
                missing.Clear();
            if (missing.Count == 0 && (!context.IncludeExisting || known.Count == 0))
                continue;

            var notes = new List<string>();
            var emptyHands = units.Count(u => u.First.Look!.Equipment.IsEmpty);
            if (known.Count > 0)
                notes.Add($"The database has {string.Join(", ", known.Select(k => $"{k.Id}: {Describe(k.Items)}"))}");
            if (emptyHands > 0)
                notes.Add($"{emptyHands} of {units.Count} held nothing: a script can give it to them, or take it away");
            if (unknown > 0)
                notes.Add($"{unknown} set(s) left out, the editor does not have their items");
            bool replaces = known.Count > 0 && !equipment.HasManySets;
            if (missing.Count > 0)
            {
                if (replaces)
                    notes.Add("A creature can have one set only: applying this replaces the one it has");
                else if (known.Count > 0)
                    notes.Add("The set is added after the others: spawns have it when their equipment id says so");
                if (missing.Count > 1)
                    notes.Add(equipment.HasManySets ? "Spawns without an equipment id have the first set" : "Only the first set can be applied, a creature can have one");
            }
            var name = units[0].Name;
            result.Add(new SniffCandidate
            {
                Id = $"equipment:{entry}", Kind = Kind, Entry = entry, Notes = notes,
                SniffGuids = units.Where(u => !u.First.Look!.Equipment.IsEmpty).Select(u => u.GuidString).Take(SniffCandidate.MaxGuids).ToList(),
                Packets = units.Where(u => !u.First.Look!.Equipment.IsEmpty).Select(u => u.First.FirstPacket).Order().Take(SniffCandidate.MaxPackets).ToList(),
                Confidence = replaces ? ExtractionConfidence.Low : known.Count == 0 && emptyHands == 0 ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                Title = missing.Count == 0 ? $"{name} ({entry}) holds the same as in the database"
                    : $"{name} ({entry}) holds {missing.First(ShownItems.InTitle, m => Describe(m.Items), " or ")}",
                Details = new
                {
                    inDatabase = known.Count, seen = units.Count,
                    missing = missing.Select(m => new { mainHand = m.Items.MainHand, offHand = m.Items.OffHand, ranged = m.Items.Ranged, seen = m.Count }).ToList()
                },
                CreateQuery = missing.Count == 0 ? null : async _ => await equipment.Add(entry, missing.Select(m => m.Items).ToList(), name)
            });
        }
    }
}
