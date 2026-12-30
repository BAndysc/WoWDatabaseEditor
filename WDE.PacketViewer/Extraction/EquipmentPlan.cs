using System.Collections.Generic;
using System.Linq;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction;

/// <summary>What one creature held when it was first seen.</summary>
/// <param name="Spawn">null = it is none of the spawns of the database, or not surely</param>
/// <param name="Items">empty = nothing</param>
public readonly record struct SeenHands(uint? Spawn, EquipmentItems Items);

/// <param name="Items">of one set</param>
/// <param name="Count">how many creatures held it</param>
public readonly record struct HeldItems(EquipmentItems Items, int Count);

/// <summary>What has to change that the creatures of an entry hold the same as in the sniff.</summary>
/// <param name="Missing">the sets the entry does not have, the one most of them held first</param>
/// <param name="ForEntry">null = nothing changes for the entry</param>
/// <param name="Spawns">the ones which need something else than the entry</param>
/// <param name="Replaces">nobody held what the entry has: it gets another set in its place</param>
public sealed record EquipmentPlan(IReadOnlyList<HeldItems> Missing, HeldSet? ForEntry, IReadOnlyList<SpawnEquipment> Spawns, bool Replaces)
{
    /// <summary>With fewer creatures the set of the entry can be the one of others.</summary>
    private const int EnoughToCorrect = 3;

    /// <summary>The only set of the entry is wrong: it gets these items, and no second one is needed. Null = it stays.</summary>
    public EquipmentItems? Correction { get; private init; }

    /// <summary>What the changed spawns hold, in a few words.</summary>
    /// <param name="spawns">of the entry, as they are now</param>
    public string DifferenceTo(IReadOnlyList<SpawnEquipment> spawns)
    {
        var changed = Spawns.Select(s => s.Guid).ToHashSet();
        return spawns.Where(s => ForEntry != null || changed.Contains(s.Guid)).All(s => s.Held.Items is { IsEmpty: true })
            ? "a set of the entry, in the database they hold nothing" : "another set than in the database";
    }

    /// <param name="seen">without the sets the core can not have</param>
    /// <param name="known">the sets of the entry</param>
    /// <param name="spawns">of the entry, as they are now</param>
    /// <param name="rules">of the core</param>
    public static EquipmentPlan Find(IReadOnlyList<SeenHands> seen, IReadOnlyList<EquipmentSet> known, IReadOnlyList<SpawnEquipment> spawns, EquipmentRules rules)
    {
        var missing = FindMissing(seen.Select(s => s.Items), known.Select(k => k.Items));
        // the ones with empty hands would hold it as well
        bool allHeld = seen.All(s => !s.Items.IsEmpty);
        var forEntry = rules.HasManySets
            ? ForEntryWithManySets(missing, known, allHeld, rules)
            : missing.Count > 0 && !known.Any(k => seen.Any(s => s.Items == k.Items)) ? new HeldSet(missing[0].Items) : (HeldSet?)null;

        if (rules.HasManySets && known.Count == 1 && missing.Count == 1 && missing[0].Count == seen.Count && seen.Count >= EnoughToCorrect)
        {
            var (old, right) = (known[0].Items, missing[0].Items);
            var corrected = spawns.Select(s => s.Held.Items == old ? s with { Held = new HeldSet(right) } : s).ToList();
            return new EquipmentPlan(missing, null, FindSpawns(seen, corrected, null, rules), true) { Correction = right };
        }

        var changed = FindSpawns(seen, spawns, forEntry, rules);
        if (rules.HasManySets && forEntry == null && changed.Count > 1 && changed.Count == spawns.Count && changed.All(s => s.Held == changed[0].Held))
            return new EquipmentPlan(missing, changed[0].Held, [], false);
        return new EquipmentPlan(missing, forEntry, changed, forEntry != null && known.Count > 0);
    }

    /// <summary>All new sets are ones of the database without some of the items: a newer client can have taken them away.</summary>
    /// <param name="known">the sets of the entry</param>
    public bool OnlyTakesItems(IReadOnlyList<EquipmentSet> known) => Missing.Count > 0 && Missing.All(m => known.Any(k => IsPartOf(m.Items, k.Items)));

    private static bool IsPartOf(EquipmentItems part, EquipmentItems all) =>
        IsPartOf(part.MainHand, all.MainHand) && IsPartOf(part.OffHand, all.OffHand) && IsPartOf(part.Ranged, all.Ranged);

    private static bool IsPartOf(uint part, uint all) => part == 0 || part == all;

    /// <summary>The sets which are not known, the one most of them held first.</summary>
    public static List<HeldItems> FindMissing(IEnumerable<EquipmentItems> seen, IEnumerable<EquipmentItems> known)
    {
        var knownSets = known.ToHashSet();
        return seen.Where(s => !s.IsEmpty && !knownSets.Contains(s)).GroupBy(s => s)
            .Select(g => new HeldItems(g.Key, g.Count())).OrderByDescending(g => g.Count).ThenBy(g => g.Items.MainHand == 0).ThenBy(g => g.Items.MainHand).ThenBy(g => g.Items.OffHand).ToList();
    }

    private static HeldSet? ForEntryWithManySets(List<HeldItems> missing, IReadOnlyList<EquipmentSet> known, bool allHeld, EquipmentRules rules)
    {
        if (known.Count > 0 || !allHeld || missing.Count == 0)
            return null;
        if (missing.Count > 1)
            return HeldSet.Random;
        return rules.SpawnsNameTheirSet ? new HeldSet(missing[0].Items) : null;
    }

    private static List<SpawnEquipment> FindSpawns(IReadOnlyList<SeenHands> seen, IReadOnlyList<SpawnEquipment> spawns, HeldSet? forEntry, EquipmentRules rules)
    {
        var changed = new List<SpawnEquipment>();
        var bySpawn = seen.Where(s => s.Spawn != null && !s.Items.IsEmpty).ToLookup(s => s.Spawn!.Value, s => s.Items);
        foreach (var spawn in spawns)
        {
            var sets = bySpawn[spawn.Guid].Distinct().ToList();
            if (sets.Count == 0 || spawn.IsLocked)
                continue;
            // another one after a respawn
            if (sets.Count > 1 && !rules.HasManySets)
                continue;
            var held = sets.Count > 1 ? HeldSet.Random : new HeldSet(sets[0]);
            var now = forEntry is { } entry && !spawn.IsOwn ? entry : spawn.Held;
            if (!now.IsRandom && now != held)
                changed.Add(spawn with { Held = held });
        }
        return changed;
    }
}
