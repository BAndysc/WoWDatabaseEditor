using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>What creatures held in their hands in the sniff, but have not in the database.</summary>
[AutoRegister]
[SingleInstance]
public class EquipmentExtractor : ISniffCandidateExtractor
{
    /// <summary>One creature can be in the middle of a script, so many are not.</summary>
    private const int EnoughToReplace = 3;

    private readonly ICachedDatabaseProvider database;
    private readonly HeldItemNames names;
    /// <summary>In percent: some lost a part of the set.</summary>
    private const int MostHands = 75;

    private readonly ICreatureEquipmentProvider? equipment;
    private readonly ISniffScriptUsageProvider? scriptUsage;

    public EquipmentExtractor(ICachedDatabaseProvider database, IParameterFactory parameters, IEnumerable<ICreatureEquipmentProvider> equipment, IEnumerable<ISniffScriptUsageProvider> scriptUsage)
    {
        this.database = database;
        names = new HeldItemNames(parameters);
        this.equipment = equipment.FirstOrDefault();
        this.scriptUsage = scriptUsage.FirstOrDefault();
    }

    public string Kind => "equipment";
    public string Description => "Weapons and other things creatures hold in the sniff, but not in the database";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (equipment == null)
            return;
        await names.LoadItemsOf(database);
        foreach (var group in context.Creatures.Where(c => c.First.Look != null && !c.First.SummonedByPlayer).GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var units = group.ToList();
            if (units.All(u => u.First.Look!.Equipment.IsEmpty) || context.PlayerSummons.Of(group.Key) != null)
                continue;
            if (await Suggest(context, group.Key, units, equipment) is { } candidate)
                result.Add(candidate);
        }
    }

    private async Task<SniffCandidate?> Suggest(SniffExtractionContext context, uint entry, List<SniffedObject> units, ICreatureEquipmentProvider provider)
    {
        var known = await provider.GetSets(entry);
        // (a script gives it to them, the next one on the spot holds something else)
        var isRandom = RandomStates.AreRandom(units, u => u, u => u.First.Look!.Equipment);
        var seen = units.Select(u => new SeenHands(isRandom ? null : SpawnOf(u), u.First.Look!.Equipment)).ToList();
        var unknown = seen.Where(s => !names.Exist(s.Items)).Select(s => s.Items).Distinct().Count();
        seen.RemoveAll(s => !names.Exist(s.Items));
        // what another creature of the same spawn holds is not changed
        var spawns = context.CreatureSpawns[entry].Where(s => s is not ChosenCreature).ToList();
        var ofSpawns = await provider.GetOfSpawns(entry, spawns);
        var plan = EquipmentPlan.Find(seen, known, ofSpawns, provider.Rules);
        // sets which only creatures without a spawn held can not be given to anybody, when the entry has no list of them
        bool changes = plan.ForEntry != null || plan.Spawns.Count > 0 || provider.Rules.HasManySets && plan.Missing.Count > 0;
        if (!changes && (!context.IncludeExisting || known.Count == 0))
            return null;

        var emptyHands = seen.Count(s => s.Items.IsEmpty);
        var name = units[0].Name;
        // a set would be replaced in the moment of the spawn
        var given = changes && plan.Missing.Count > 0 && scriptUsage != null ? await scriptUsage.FindEquipmentAtSpawn(entry) : null;
        var ofScript = given is { Count: > 0 };
        var givesThese = ofScript && Amounts.IsAtLeast(plan.Missing.Where(m => given!.Contains(m.Items)).Sum(m => m.Count), plan.Missing.Sum(m => m.Count), MostHands);
        // there is nothing to decide
        if (givesThese && !context.IncludeExisting)
            return null;
        var notes = Notes(plan, known, units.Count, emptyHands, unknown, changes, provider.Rules);
        if (isRandom && changes)
            notes.Insert(0, "The next ones on the same spots held something else: a script draws it at each spawn, so no spawn gets a set");
        if (ofScript)
            notes.Insert(0, givesThese ? "Its script gives it these sets when it spawns"
                : $"When it spawns, its script lets it hold {given!.First(ShownItems.InNote, names.Describe, " or ")}: change the script instead, it replaces what the database gives");
        var wasTaken = changes && context.HasNewerClient && plan.OnlyTakesItems(known);
        // there is nothing to decide
        if (wasTaken && !context.IncludeExisting)
            return null;
        if (wasTaken)
            notes.Insert(0, "They only lack items of the set in the database, and the sniff is of a newer client than the core: probably it took them away");
        var isOfNewerClient = changes && plan.Correction != null && context.HasNewerClient;
        if (isOfNewerClient)
            notes.Insert(0, DraftQuestion.Of("The sniff is of a newer client than the core, and some items were exchanged for others later: is the set in the database really wrong?"));
        var held = units.Where(u => !u.First.Look!.Equipment.IsEmpty).ToList();
        return new SniffCandidate
        {
            Id = $"equipment:{entry}", Kind = Kind, Entry = entry, Notes = notes,
            SniffGuids = held.Select(u => u.GuidString).Take(SniffCandidate.MaxGuids).ToList(),
            Packets = held.Select(u => u.First.FirstPacket).Order().Take(SniffCandidate.MaxPackets).ToList(),
            Confidence = ofScript || wasTaken || isOfNewerClient ? ExtractionConfidence.Low : ConfidenceOf(plan, known, emptyHands),
            Title = !changes ? $"{name} ({entry}) holds the same as in the database"
                : plan.Missing.Count == 0 ? $"{name} ({entry}): {(plan.ForEntry != null ? "all spawns hold" : plan.Spawns.Count == 1 ? "1 spawn holds" : $"{plan.Spawns.Count} spawns hold")} {plan.DifferenceTo(ofSpawns)}"
                : $"{name} ({entry}) holds {plan.Missing.First(ShownItems.InTitle, m => names.Describe(m.Items), " or ")}",
            Details = new
            {
                inDatabase = known.Count, seen = units.Count, spawns = plan.Spawns.Count,
                missing = plan.Missing.Select(m => new { mainHand = m.Items.MainHand, offHand = m.Items.OffHand, ranged = m.Items.Ranged, seen = m.Count }).ToList()
            },
            CreateQuery = !changes ? null : async _ => await provider.Change(new EquipmentChange(entry, name)
            {
                CorrectFirst = plan.Correction, NewSets = plan.Correction != null ? [] : plan.Missing.Select(m => m.Items).ToList(), ForEntry = plan.ForEntry, Spawns = plan.Spawns
            })
        };
    }

    private static uint? SpawnOf(SniffedObject unit) => unit.AlternativeSpawns.Count == 0 ? unit.DatabaseCreature?.Guid : null;

    private static ExtractionConfidence ConfidenceOf(EquipmentPlan plan, IReadOnlyList<EquipmentSet> known, int emptyHands) =>
        plan.Replaces && plan.Missing[0].Count < EnoughToReplace ? ExtractionConfidence.Low
        : known.Count == 0 && emptyHands == 0 && plan.Missing.Count == 1 ? ExtractionConfidence.High
        : ExtractionConfidence.Medium;

    private List<string> Notes(EquipmentPlan plan, IReadOnlyList<EquipmentSet> known, int seen, int emptyHands, int unknown, bool changes, EquipmentRules rules)
    {
        var notes = new List<string>();
        if (known.Count > 0)
            notes.Add($"The database has {string.Join(", ", known.Select(k => $"{k.Id}: {names.Describe(k.Items)}"))}");
        if (emptyHands > 0)
            notes.Add($"{emptyHands} of {seen} held nothing: a script can give it to them, or take it away");
        if (unknown > 0)
            notes.Add($"{unknown} set(s) left out, the editor does not have their items");
        if (!changes)
            return notes;

        if (plan.Correction != null)
            notes.Add($"All {seen} seen ones hold another set than the only one of the entry: that one is corrected");
        else if (plan.Replaces)
            notes.Add($"Nobody held the set of the entry: it is replaced by the one {plan.Missing[0].Count} of {seen} held");
        else if (plan.ForEntry is { } forEntry)
            notes.Add(forEntry.IsRandom ? "All spawns get a random one of the sets" : "All creatures of the entry get the set");
        if (plan.Spawns.Count > 0)
            notes.Add($"{(plan.Spawns.Count == 1 ? "1 spawn gets" : $"{plan.Spawns.Count} spawns get")} {(plan.Spawns.All(s => s.Held.IsRandom) ? "a random one of the sets, they held different ones" : "what they held")}");
        else if (rules.HasManySets && plan is { ForEntry: null, Correction: null })
            notes.Add("The set is only added: no spawn of the database was seen with it");
        return notes;
    }
}
