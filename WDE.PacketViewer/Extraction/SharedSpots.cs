using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Pools;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction;

/// <summary>A spawn of the database, of a creature or an object.</summary>
/// <param name="Place">with the guid</param>
/// <param name="Entry">0 = one of several</param>
/// <param name="Facing">null = it does not matter</param>
/// <param name="PhaseMask">where the core has masks</param>
/// <param name="PhaseId">where it has ids</param>
/// <param name="EquipmentId">of a creature</param>
internal readonly record struct OwnedSpot(PlacedSpawn Place, uint Entry, float? Facing, uint? PhaseMask, SmallReadOnlyList<int>? PhaseId, int EquipmentId)
{
    public uint Guid => Place.Guid;
    public Vector3 Position => Place.Position;

    public static OwnedSpot Of(ICreature spawn) =>
        new(new PlacedSpawn(spawn.Guid, spawn.Map, new Vector3(spawn.X, spawn.Y, spawn.Z)), spawn.Entry, spawn.O, spawn.PhaseMask, spawn.PhaseId, spawn.EquipmentId);

    /// <summary>(many objects have only one of the angle and the rotation)</summary>
    public static OwnedSpot Of(IGameObject spawn) =>
        new(new PlacedSpawn(spawn.Guid, spawn.Map, new Vector3(spawn.X, spawn.Y, spawn.Z)), spawn.Entry, null, spawn.PhaseMask, spawn.PhaseId, 0);
}

/// <summary>A spawn of the database on which others appear as well.</summary>
/// <param name="Spawn">which has only some of them</param>
/// <param name="Known">what can be there by the database</param>
/// <param name="Places">of the others, each of another entry</param>
/// <param name="Alike">so many spots are shared by the same ones</param>
/// <param name="Confidence">that all of them belong to the spawn</param>
/// <param name="IsReplaced">nobody saw what the database has there, on none of its spawns</param>
/// <param name="IsOnWay">the seen one moves around the spawn, and was not seen exactly there</param>
internal sealed record SharedSpot(OwnedSpot Spawn, IReadOnlyList<uint> Known, IReadOnlyList<SeenPlace> Places, int Alike, ExtractionConfidence Confidence, bool IsReplaced = false, bool IsOnWay = false)
{
    /// <summary>First the ones of the database.</summary>
    public List<uint> Entries => [.. Known, .. Places.Select(p => p.Units[0].Entry)];

    public bool IsGameObject => Places[0].Units[0].IsGameObject;

    /// <summary>Then a random choice of the server would be wrong.</summary>
    public bool IsNoChoice => Confidence == ExtractionConfidence.Low && !IsReplaced && !IsOnWay;

    public string Note => IsReplaced ? $"The same ones share {Alike} {(Alike == 1 ? "spot" : "spots")}, but what the database has there was never seen on any of its spawns: rather it is wrong, or of another phase or time, and the seen one belongs there alone"
        : IsOnWay ? $"The same ones share {Alike} spots. This one was not seen exactly on the spawn, but it moves around it, and what the database has there was never seen: probably it is one more of these spots" : Confidence switch
    {
        ExtractionConfidence.High => $"The same ones share {Alike} spots, and never two of them were there at once: each time the server chooses one",
        ExtractionConfidence.Medium => "Never two of them were there at once: each time the server chooses one",
        _ => "Never two of them were there at once, but each of them is there only once in the world: rather one takes the place of the other for a phase, an event or the time of the day, or the wrong one is in the database. Nothing is written for it: with a random choice each would be missing half of the time"
    };
}

/// <summary>Finds the spots on which one of several creatures or objects appears, e.g. a man or a woman: one without a spawn stands exactly where the
/// database has another one, and never both were there.</summary>
internal sealed class SharedSpots
{
    /// <summary>In yards, and the facing in radians: only rounded numbers differ.</summary>
    internal const float SameSpot = 0.3f;
    private const float SameFacing = 0.05f;
    /// <summary>So close the player is in the same phases, in yards.</summary>
    private const float SamePhaseYards = 100;
    /// <summary>By chance it is not so many times the same.</summary>
    private const int SurelyAlike = 3;
    /// <summary>When each time one of two is chosen, one of them is hardly missing so often.</summary>
    private const int ManySights = 5;
    /// <summary>In yards, for two entries which share other spots surely.</summary>
    private const float NearWay = 3, HighestAbove = 15;
    /// <summary>In percent of their common spots: an egg lies in a nest, also when somebody took it from some of them.</summary>
    private const int Together = 20;

    /// <summary>Two entries, no matter which of them the database has.</summary>
    private readonly record struct Pair(uint Lower, uint Higher)
    {
        public static Pair Of(uint one, uint other) => new(Math.Min(one, other), Math.Max(one, other));
    }

    private readonly Dictionary<SeenPlace, SharedSpot> spotOfPlace = new();
    private readonly Dictionary<SeenPlace, SeenPlace> inTurn = new();
    /// <summary>How many spots two entries share, in the sniffs and in the database.</summary>
    private readonly Dictionary<Pair, int> ofCreatures = new(), ofObjects = new();

    /// <returns>null = nothing else has a spawn there</returns>
    public SharedSpot? Of(SeenPlace place) => spotOfPlace.GetValueOrDefault(place);

    /// <summary>An earlier place without a spawn, on the same spot: never both were there.</summary>
    public SeenPlace? InTurnWith(SeenPlace place) => inTurn.GetValueOrDefault(place);

    /// <summary>The ones which share many other spots with each of these: probably they appear here as well.</summary>
    /// <param name="isGameObject">false = creatures</param>
    /// <param name="entries">of one spot</param>
    public IReadOnlyList<uint> PartnersOf(bool isGameObject, IReadOnlyList<uint> entries)
    {
        var shared = isGameObject ? ofObjects : ofCreatures;
        return [.. shared.Keys.SelectMany(pair => new[] { pair.Lower, pair.Higher }).Distinct().Where(other => !entries.Contains(other)
            && entries.All(entry => shared.GetValueOrDefault(Pair.Of(entry, other)) >= SurelyAlike)).Order()];
    }

    /// <param name="context">the sniffs</param>
    /// <param name="database">for the other spawns</param>
    /// <param name="places">where something without a spawn was seen</param>
    public static async Task<SharedSpots> Find(SniffExtractionContext context, IDatabaseProvider database, IReadOnlyList<SeenPlace> places)
    {
        var result = new SharedSpots();
        var (ofObjects, ofCreatures) = (places.Where(p => p.Units[0].IsGameObject).ToList(), places.Where(p => !p.Units[0].IsGameObject).ToList());

        var creatures = new List<OwnedSpot>();
        foreach (var map in ofCreatures.Select(p => p.Units[0].Map).Distinct())
            creatures.AddRange((await database.GetCreaturesByMapAsync(map)).Select(OwnedSpot.Of));
        result.Add(context.Creatures, creatures, (await database.GetCreatureSpawnChoicesAsync()).ToLookup(c => c.Spawn.Guid, c => c.Entry),
            item => SiblingSpawns.Of(context.CreatureSpawns.GetValueOrDefault(item.Entry) ?? [], item.Map), ofCreatures);

        var objects = new List<OwnedSpot>();
        foreach (var map in ofObjects.Select(p => p.Units[0].Map).Distinct())
            objects.AddRange((await database.GetGameObjectsByMapAsync(map)).Select(OwnedSpot.Of));
        result.Add(context.GameObjects, objects, (await database.GetGameObjectSpawnChoicesAsync()).ToLookup(c => c.Spawn.Guid, c => c.Entry),
            item => SiblingSpawns.Of(context.GameObjectSpawns.Of(item.Entry), item.Map), ofObjects);
        return result;
    }

    /// <param name="units">all which were seen, of the kind of the places</param>
    /// <param name="spawns">of the maps in the database</param>
    /// <param name="known">what can be at the spawns with several</param>
    /// <param name="siblingsOf">the other spawns of the entry of one</param>
    /// <param name="places">where something without a spawn was seen</param>
    public void Add(IReadOnlyList<SniffedObject> units, IReadOnlyList<OwnedSpot> spawns, ILookup<uint, uint> known, Func<SniffedObject, SiblingSpawns> siblingsOf, IReadOnlyList<SeenPlace> places)
    {
        var unitsOfSpawn = units.Where(u => u.DatabaseGuid != null).ToLookup(u => u.DatabaseGuid!.Value);
        var spawnsOfCell = spawns.ToLookup(s => SpotCell.Of(s.Place.Map, s.Position));
        var together = FindTogether(units);
        var found = places.Select(p => (Spawn: SpawnAt(p), Place: p)).Where(f => f.Spawn != null).Select(f => (Spawn: f.Spawn!.Value, f.Place)).ToList();
        var alike = found.CountBy(f => Pair.Of(f.Spawn.Entry, f.Place.Units[0].Entry)).ToDictionary();
        found.RemoveAll(f => Pair.Of(f.Spawn.Entry, f.Place.Units[0].Entry) is var pair && AreTogether(pair, alike[pair]));

        var shared = places.Count > 0 && places[0].Units[0].IsGameObject ? ofObjects : ofCreatures;
        foreach (var (pair, times) in alike)
            if (!AreTogether(pair, times))
                shared[pair] = times;
        foreach (var ofSpawn in known)
        {
            var choices = ofSpawn.Distinct().Order().ToList();
            for (int i = 0; i < choices.Count; ++i)
                for (int j = i + 1; j < choices.Count; ++j)
                    shared[Pair.Of(choices[i], choices[j])] = shared.GetValueOrDefault(Pair.Of(choices[i], choices[j])) + 1;
        }

        var loose = FindLoose();
        found.AddRange(loose);
        var looseGuids = loose.Select(f => f.Spawn.Guid).ToHashSet();

        var sights = found.GroupBy(f => Pair.Of(f.Spawn.Entry, f.Place.Units[0].Entry)).ToDictionary(g => g.Key, g => g.Sum(f => f.Place.Units.Count));
        // 0 = one of several. (when each of two has spawns on which the other one was seen, both are right)
        var seenEntries = units.Where(u => u.DatabaseGuid != null).Select(u => u.Entry).Concat(found.Select(f => f.Place.Units[0].Entry)).Append(0u).ToHashSet();

        var spawnCounts = spawns.CountBy(s => s.Entry).ToDictionary();
        foreach (var ofSpawn in found.GroupBy(f => f.Spawn.Guid))
        {
            var spawn = ofSpawn.First().Spawn;
            var others = ofSpawn.Select(f => f.Place).DistinctBy(p => p.Units[0].Entry).ToList();
            var times = others.Min(p => alike[Pair.Of(spawn.Entry, p.Units[0].Entry)]);
            var isUnique = spawnCounts.GetValueOrDefault(spawn.Entry) == 1 && others.TrueForAll(p => spawnCounts.GetValueOrDefault(p.Units[0].Entry) <= 1);
            var isReplaced = others is [var only] && !seenEntries.Contains(spawn.Entry) && sights[Pair.Of(spawn.Entry, only.Units[0].Entry)] >= ManySights;
            var spot = new SharedSpot(spawn, KnownOf(spawn), others, times, IsReplaced: isReplaced, IsOnWay: looseGuids.Contains(spawn.Guid), Confidence: isReplaced ? ExtractionConfidence.Low :
                looseGuids.Contains(spawn.Guid) ? ExtractionConfidence.Medium : times >= SurelyAlike ? ExtractionConfidence.High : isUnique ? ExtractionConfidence.Low : ExtractionConfidence.Medium);
            if (isReplaced)
                shared.Remove(Pair.Of(spawn.Entry, others[0].Units[0].Entry));
            foreach (var (_, place) in ofSpawn)
                spotOfPlace[place] = spot;
        }

        var earlier = new Dictionary<SpotCell, List<SeenPlace>>();
        foreach (var place in places.Where(p => !spotOfPlace.ContainsKey(p)))
        {
            var cell = SpotCell.Of(place.Units[0].Map, place.Position);
            var other = cell.Around().SelectMany(c => earlier.GetValueOrDefault(c) ?? []).FirstOrDefault(o => o.Units[0].Entry != place.Units[0].Entry
                && Vector3.Distance(o.Position, place.Position) <= SameSpot && !WereTogether(o.Units, place.Units) && !AreTogether(Pair.Of(o.Units[0].Entry, place.Units[0].Entry), 1));
            if (other != null)
                inTurn[place] = other;
            else if (earlier.TryGetValue(cell, out var there))
                there.Add(place);
            else
                earlier[cell] = [place];
        }
        return;

        // two which share many spots exactly share the others, too, where the moving one was not seen exactly at its home
        List<(OwnedSpot Spawn, SeenPlace Place)> FindLoose()
        {
            var result = new List<(OwnedSpot, SeenPlace)>();
            var pairs = alike.Where(p => p.Value >= SurelyAlike && !AreTogether(p.Key, p.Value)).Select(p => p.Key).ToList();
            if (pairs.Count == 0)
                return result;
            var used = found.Select(f => f.Spawn.Guid).ToHashSet();
            var exact = found.Select(f => f.Place).ToHashSet();
            foreach (var place in places.Where(p => p.Units[0].Moves > 0 && !exact.Contains(p)))
            {
                var item = place.Units[0];
                var siblings = siblingsOf(item);
                var close = spawns.Where(s => s.Place.Map == item.Map && s.Entry != item.Entry && pairs.Contains(Pair.Of(s.Entry, item.Entry)) && !used.Contains(s.Guid) && !unitsOfSpawn[s.Guid].Any()
                        && item.CanBeIn(s.PhaseId) && !siblings.AreInOtherPhaseThan(s.PhaseMask, s.PhaseId))
                    .Select(s => (Spawn: s, Yards: YardsFromWay(place, s.Position))).Where(s => s.Yards <= NearWay).ToList();
                if (close.Count == 0)
                    continue;
                var spawn = close.MinBy(s => s.Yards).Spawn;
                used.Add(spawn.Guid);
                result.Add((spawn, place));
            }
            return result;
        }

        bool AreTogether(Pair pair, int apart) => together.TryGetValue(pair, out var times) && Amounts.IsAtLeast(times, times + apart, Together);

        IReadOnlyList<uint> KnownOf(OwnedSpot spawn) => known.Contains(spawn.Guid) ? [.. known[spawn.Guid].Distinct()] : spawn.Entry != 0 ? [spawn.Entry] : [];

        // whoever is in the phase of the spawn was around, too: it is no other phase then for the player
        bool IsPhaseSeenWith(OwnedSpot spawn, SeenPlace place) => spawns.Any(other => other.Guid != spawn.Guid && other.Place.Map == spawn.Place.Map && other.PhaseMask == spawn.PhaseMask
            && Equals(other.PhaseId, spawn.PhaseId) && Vector3.Distance(other.Position, spawn.Position) <= SamePhaseYards && WereTogether(unitsOfSpawn[other.Guid], place.Units));

        OwnedSpot? SpawnAt(SeenPlace place)
        {
            var item = place.Units[0];
            if (item.Position is not { } at)
                return null;
            var siblings = siblingsOf(item);
            var cameWith = SpawnPhases.FoundFor(item);
            foreach (var spawn in SpotCell.Of(item.Map, at).Around().SelectMany(c => spawnsOfCell[c]))
                if (Vector3.Distance(at, spawn.Position) <= SameSpot && (spawn.Facing is not { } facing || MathF.Abs(MathF.IEEERemainder(facing - item.First.FirstOrientation ?? float.NaN, MathF.Tau)) <= SameFacing)
                    && item.CanBeIn(spawn.PhaseId) && (!siblings.AreInOtherPhaseThan(spawn.PhaseMask, spawn.PhaseId) || IsPhaseSeenWith(spawn, place)) && SniffExtractionContext.PhasePenalty(cameWith, spawn.PhaseId) == 0
                    && !WereTogether(unitsOfSpawn[spawn.Guid], place.Units) && KnownOf(spawn) is { Count: > 0 } entries && !entries.Contains(item.Entry))
                    return spawn;
            return null;
        }
    }

    /// <summary>From where it moves, or from the middle of its circles. The height does not matter, as those who fly do it above their home.</summary>
    private static float YardsFromWay(SeenPlace place, Vector3 spawn)
    {
        if (MathF.Abs(place.Position.Z - spawn.Z) > HighestAbove)
            return float.MaxValue;
        var home = Flat(spawn);
        var yards = Vector3.Distance(Flat(place.Position), home);
        foreach (var track in place.Units.SelectMany(u => u.Tracks))
        {
            var way = track.Points.Select(p => p with { Position = Flat(p.Position) }).ToList();
            if (track.IsCyclic && way.Count > 0)
            {
                yards = MathF.Min(yards, Vector3.Distance(way.Aggregate(Vector3.Zero, (sum, p) => sum + p.Position) / way.Count, home));
                way.Add(way[0]);
            }
            yards = MathF.Min(yards, PatrolPathFinder.DistanceTo(way, home));
        }
        return yards;

        static Vector3 Flat(Vector3 position) => position with { Z = 0 };
    }

    private static bool WereTogether(IEnumerable<SniffedObject> some, List<SniffedObject> others) => some.Any(s => others.Exists(o => SniffExtractionContext.Overlap(s, o)));

    /// <summary>How many times two entries were on one spot at the same time.</summary>
    private static Dictionary<Pair, int> FindTogether(IReadOnlyList<SniffedObject> units)
    {
        var result = new Dictionary<Pair, int>();
        var seen = new Dictionary<SpotCell, List<SniffedObject>>();
        foreach (var unit in units)
        {
            if (unit.Moves > 0 || unit.IsSummon || unit.Position is not { } position)
                continue;
            var cell = SpotCell.Of(unit.Map, position);
            foreach (var other in cell.Around().SelectMany(c => seen.GetValueOrDefault(c) ?? []))
                if (other.Entry != unit.Entry && Vector3.Distance(other.Position!.Value, position) <= SameSpot && SniffExtractionContext.Overlap(other, unit))
                    result[Pair.Of(other.Entry, unit.Entry)] = result.GetValueOrDefault(Pair.Of(other.Entry, unit.Entry)) + 1;
            if (seen.TryGetValue(cell, out var there))
                there.Add(unit);
            else
                seen[cell] = [unit];
        }
        return result;
    }
}
