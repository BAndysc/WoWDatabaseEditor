using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Extraction;

/// <summary>Chests of a dungeon which are only at some of their places each time. (elsewhere another player can have taken them)</summary>
/// <param name="context">the seen objects and their spawns</param>
/// <param name="isUsedUp">whether the entry is one which a player takes</param>
internal sealed class EmptyPlaces(SniffExtractionContext context, Func<uint, bool> isUsedUp)
{
    /// <summary>In yards: so close the player sees everything in a dungeon.</summary>
    private const float InSight = 30;
    /// <summary>A single one can be a wrong spawn.</summary>
    private const int Fewest = 2;
    /// <summary>In percent, of the passed ones.</summary>
    private const int NotJustWrong = 15;

    /// <param name="Empty">nothing was there</param>
    /// <param name="Passed">the player was near them</param>
    public readonly record struct Count(int Empty, int Passed);

    private readonly Dictionary<(uint Entry, int Map), Count?> counts = [];

    /// <returns>null = it is always at all of them, as far as that was seen</returns>
    public Count? Of(SniffedObject item) => IsChestOfDungeon(item) ? CountOf(item.Entry, item.Map) : null;

    /// <returns>another entry on the map which is only at some of its places, null = there is none</returns>
    public uint? OtherLike(SniffedObject item) => !IsChestOfDungeon(item) ? null :
        entriesOf[item.Map].Where(entry => entry != item.Entry && isUsedUp(entry) && CountOf(entry, item.Map) != null).Select(entry => (uint?)entry).FirstOrDefault();

    private readonly ILookup<int, uint> entriesOf = context.GameObjects.Select(o => (o.Map, o.Entry)).Distinct().ToLookup(o => o.Map, o => o.Entry);

    private bool IsChestOfDungeon(SniffedObject item) => item.IsGameObject && context.Sniffs[item.Sightings[0].Sniff].IsDungeon(item.Map) && isUsedUp(item.Entry);

    private Count? CountOf(uint entry, int map)
    {
        if (!counts.TryGetValue((entry, map), out var count))
            counts[(entry, map)] = count = Compare(entry, map);
        return count;
    }

    private Count? Compare(uint entry, int map)
    {
        // another entry can be at the place instead
        var seen = context.GameObjects.Where(o => o.Entry == entry && o.Map == map).Select(o => o.Position).OfType<Vector3>().ToList();
        var passed = context.GameObjectSpawns.Of(entry).Where(spawn => spawn.Map == map).Select(spawn => new Vector3(spawn.X, spawn.Y, spawn.Z))
            .Where(place => context.Sniffs.Any(sniff => sniff.PlayerTrack.WasNear(map, new ScenePosition(place.X, place.Y, place.Z), InSight))).ToList();
        return Compare(passed, seen);
    }

    /// <param name="passed">the places of the database which the player was near</param>
    /// <param name="seen">where one of the entry was</param>
    internal static Count? Compare(IReadOnlyList<Vector3> passed, List<Vector3> seen)
    {
        var empty = passed.Count(place => !seen.Exists(at => Vector3.Distance(at, place) <= SniffExtractionContext.MatchDistance));
        return empty >= Fewest && empty * 100 >= passed.Count * NotJustWrong ? new Count(empty, passed.Count) : null;
    }
}
