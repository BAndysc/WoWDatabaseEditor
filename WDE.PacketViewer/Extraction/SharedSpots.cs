using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>A spawn of the database on which other creatures appear as well.</summary>
/// <param name="Spawn">which has only some of them</param>
/// <param name="Known">what can be there by the database</param>
/// <param name="Places">of the others, each of another entry</param>
/// <param name="Alike">so many spots are shared by the same creatures</param>
/// <param name="Confidence">that all of them belong to the spawn</param>
internal sealed record SharedSpot(ICreature Spawn, IReadOnlyList<uint> Known, IReadOnlyList<SeenPlace> Places, int Alike, ExtractionConfidence Confidence)
{
    /// <summary>First the ones of the database.</summary>
    public List<uint> Entries => [.. Known, .. Places.Select(p => p.Units[0].Entry)];

    public string Note => Confidence switch
    {
        ExtractionConfidence.High => $"The same creatures share {Alike} spots, and never two of them were there at once: each time the server chooses one",
        ExtractionConfidence.Medium => "Never two of them were there at once: each time the server chooses one",
        _ => "Never two of them were there at once, but each of them is there only once in the world: rather one takes the place of the other for a phase, an event or the time of the day"
    };
}

/// <summary>Finds the spots on which one of several creatures appears, e.g. a man or a woman: a creature without a spawn stands exactly where the
/// database has another one, and never both were there.</summary>
internal sealed class SharedSpots
{
    /// <summary>In yards and in radians: only rounded numbers differ.</summary>
    private const float SameSpot = 0.3f, SameFacing = 0.05f;
    /// <summary>By chance it is not so many times the same.</summary>
    private const int SurelyAlike = 3;

    private readonly record struct Cell(int X, int Y)
    {
        public static Cell Of(float x, float y) => new((int)MathF.Floor(x), (int)MathF.Floor(y));
    }

    /// <summary>Two entries, no matter which of them the database has.</summary>
    private readonly record struct Pair(uint Lower, uint Higher)
    {
        public static Pair Of(uint one, uint other) => new(Math.Min(one, other), Math.Max(one, other));
    }

    private readonly Dictionary<SeenPlace, SharedSpot> spotOfPlace = new();

    private SharedSpots()
    {
    }

    /// <returns>null = nothing else has a spawn there</returns>
    public SharedSpot? Of(SeenPlace place) => spotOfPlace.GetValueOrDefault(place);

    /// <param name="creatures">which were seen</param>
    /// <param name="spawnsOfEntry">of the database</param>
    /// <param name="database">for the other spawns</param>
    /// <param name="places">where something without a spawn was seen</param>
    public static async Task<SharedSpots> Find(IReadOnlyList<SniffedObject> creatures, IReadOnlyDictionary<uint, IReadOnlyList<ICreature>> spawnsOfEntry, IDatabaseProvider database, IReadOnlyList<SeenPlace> places)
    {
        var unitsOfSpawn = creatures.Where(c => c.DatabaseCreature != null).ToLookup(c => c.DatabaseCreature!.Guid);
        var known = (await database.GetCreatureSpawnChoicesAsync()).ToLookup(c => c.Spawn.Guid, c => c.Entry);
        var found = new List<(ICreature Spawn, SeenPlace Place)>();
        var spawnsOnMaps = new Dictionary<uint, int>();
        foreach (var ofMap in places.Where(p => !p.Units[0].IsGameObject).GroupBy(p => p.Units[0].Map))
        {
            var all = await database.GetCreaturesByMapAsync(ofMap.Key);
            foreach (var (entry, count) in all.CountBy(s => s.Entry))
                spawnsOnMaps[entry] = spawnsOnMaps.GetValueOrDefault(entry) + count;
            var spawns = all.ToLookup(s => Cell.Of(s.X, s.Y));
            foreach (var place in ofMap)
                if (SpawnAt(place, spawns, s => KnownOf(s, known)) is { } spawn)
                    found.Add((spawn, place));
        }

        var result = new SharedSpots();
        var alike = found.CountBy(f => Pair.Of(f.Spawn.Entry, f.Place.Units[0].Entry)).ToDictionary();
        foreach (var ofSpawn in found.GroupBy(f => f.Spawn.Guid))
        {
            var spawn = ofSpawn.First().Spawn;
            var others = ofSpawn.Select(f => f.Place).DistinctBy(p => p.Units[0].Entry).ToList();
            var times = others.Min(p => alike[Pair.Of(spawn.Entry, p.Units[0].Entry)]);
            var isUnique = spawnsOnMaps.GetValueOrDefault(spawn.Entry) == 1 && others.TrueForAll(p => spawnsOnMaps.GetValueOrDefault(p.Units[0].Entry) <= 1);
            var spot = new SharedSpot(spawn, KnownOf(spawn, known), others, times,
                times >= SurelyAlike ? ExtractionConfidence.High : isUnique ? ExtractionConfidence.Low : ExtractionConfidence.Medium);
            foreach (var (_, place) in ofSpawn)
                result.spotOfPlace[place] = spot;
        }
        return result;

        ICreature? SpawnAt(SeenPlace place, ILookup<Cell, ICreature> spawns, Func<ICreature, IReadOnlyList<uint>> knownOf)
        {
            var item = place.Units[0];
            if (item.Position is not { } at || item.First.FirstOrientation is not { } facing)
                return null;
            var siblings = SiblingSpawns.Of(spawnsOfEntry.GetValueOrDefault(item.Entry) ?? [], item.Map);
            var cameWith = SpawnPhases.FoundFor(item);
            var (x, y) = Cell.Of(at.X, at.Y);
            for (int i = x - 1; i <= x + 1; ++i)
                for (int j = y - 1; j <= y + 1; ++j)
                    foreach (var spawn in spawns[new Cell(i, j)])
                        if (Vector3.Distance(at, new Vector3(spawn.X, spawn.Y, spawn.Z)) <= SameSpot && MathF.Abs(MathF.IEEERemainder(spawn.O - facing, MathF.Tau)) <= SameFacing
                            && !siblings.AreInOtherPhaseThan(spawn) && SniffExtractionContext.PhasePenalty(cameWith, spawn.PhaseId) == 0
                            && !unitsOfSpawn[spawn.Guid].Any(u => place.Units.Any(p => SniffExtractionContext.Overlap(u, p)))
                            && knownOf(spawn) is { Count: > 0 } entries && !entries.Contains(item.Entry))
                            return spawn;
            return null;
        }
    }

    private static IReadOnlyList<uint> KnownOf(ICreature spawn, ILookup<uint, uint> known) =>
        known.Contains(spawn.Guid) ? [.. known[spawn.Guid].Distinct()] : spawn.Entry != 0 ? [spawn.Entry] : [];
}
