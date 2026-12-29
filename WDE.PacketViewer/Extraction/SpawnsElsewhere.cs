using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.PacketViewer.Extraction.Combat;

namespace WDE.PacketViewer.Extraction;

/// <summary>Spawns of an entry in places where the sniffs show none of its creatures. Some entries, e.g. invisible helpers, do something else in each place:
/// what was seen in one of them belongs to the spawns there, and not to the entry.</summary>
/// <param name="Count">so many spawns are elsewhere</param>
/// <param name="All">the spawns of the entry</param>
/// <param name="Seen">the guids of the spawns which did it</param>
public readonly record struct SpawnsElsewhere(int Count, int All, IReadOnlyList<uint> Seen)
{
    /// <summary>In yards: farther from all creatures of the sniffs it is another place.</summary>
    private const float OtherPlace = 1000;
    /// <summary>One of so many has to be elsewhere, fewer are left over from something.</summary>
    private const int LeastShare = 4;

    /// <param name="spawns">of the entry in the database</param>
    /// <param name="creatures">of the entry in the sniffs</param>
    /// <param name="units">the ones of them which did it</param>
    /// <returns>null = all spawns are where the creatures were seen</returns>
    public static SpawnsElsewhere? Find(IReadOnlyList<ICreature> spawns, IReadOnlyList<SniffedObject> creatures, IReadOnlySet<string> units)
    {
        // (the only one came along: its spawn is on a ship, or a script brought it)
        if (spawns.Count == 1 && creatures.Any(c => c.DatabaseGuid == null))
            return null;
        var elsewhere = spawns.Count(s => !creatures.Any(c => IsNear(s, c)));
        return elsewhere == 0 || elsewhere * LeastShare < spawns.Count ? null
            : new SpawnsElsewhere(elsewhere, spawns.Count, [.. creatures.Where(c => units.Contains(c.GuidString)).Select(c => c.DatabaseGuid).OfType<uint>().Distinct().Order()]);
    }

    private static bool IsNear(ICreature spawn, SniffedObject creature) =>
        spawn.Map == creature.Map && creature.Position is { } at && Vector3.Distance(at, new Vector3(spawn.X, spawn.Y, spawn.Z)) < OtherPlace;

    public bool AreMost => Count * 2 > All;

    public string Describe(string what) =>
        $"{Count} of the {All} spawns of the entry are in other places, where the sniff shows none of them. With a script of the entry they all cast {what}. " +
        "When it is a helper which does something else in each place, the script belongs to the spawns seen here" +
        (Seen.Count > 0 ? $" (guid {Seen.First(ShownItems.InNote)}), one for each" : ", but the database has none of them yet");
}
