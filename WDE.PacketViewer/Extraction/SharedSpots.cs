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
    /// <summary>The creature of the spawn walks the same path as the others.</summary>
    public bool IsSameWay { get; init; }

    /// <summary>More spawns of the database on the very spot, of entries which take turns with these on others.</summary>
    public IReadOnlyList<OwnedSpot> AlsoThere { get; init; } = [];

    /// <summary>Nobody saw what the database has there: the choice is a conclusion.</summary>
    public bool IsOtherUnseen { get; init; }

    private string InTurn => IsOtherUnseen ? "what the database has on this one was not seen" : "never two of them were there at once";

    private string InTurnAtStart => $"{char.ToUpperInvariant(InTurn[0])}{InTurn[1..]}";

    /// <summary>First the ones of the database.</summary>
    public List<uint> Entries => [.. Known, .. AlsoThere.Select(s => s.Entry), .. Places.Select(p => p.Units[0].Entry)];

    public bool IsGameObject => Places[0].Units[0].IsGameObject;

    /// <summary>Then a random choice of the server would be wrong.</summary>
    public bool IsNoChoice => Confidence == ExtractionConfidence.Low && !IsReplaced && !IsOnWay;

    private string Choice => IsOtherUnseen ? "probably the server chooses one each time" : "each time the server chooses one";

    public string Note => IsReplaced ? $"The same ones share {Alike} {(Alike == 1 ? "spot" : "spots")}, but what the database has there was never seen on any of its spawns: rather it is wrong, or of another phase or time, and the seen one belongs there alone"
        : IsOnWay ? $"The same ones share {Alike} spots. This one was not seen exactly on the spawn, but it moves around it, and what the database has there was never seen: probably it is one more of these spots"
        : IsSameWay && !IsNoChoice ? $"They walk the same path, and {InTurn}: {Choice}" : Confidence switch
    {
        ExtractionConfidence.High => $"The same ones share {Alike} spots, and {InTurn}: {Choice}",
        ExtractionConfidence.Medium => $"{InTurnAtStart}: {Choice}",
        _ => $"{InTurnAtStart}, but each of them is there only once in the world: rather one takes the place of the other for a phase, an event or the time of the day, or the wrong one is in the database. Nothing is written for it: with a random choice each would be missing half of the time"
    };
}

/// <summary>Finds the spots on which one of several creatures or objects appears, e.g. a man or a woman: one without a spawn stands exactly where the
/// database has another one, and never both were there.</summary>
internal sealed class SharedSpots
{
    /// <summary>In yards, and the facing in radians: only rounded numbers differ.</summary>
    internal const float SameSpot = 0.3f;
    private const float SameFacing = 0.05f;
    /// <summary>In yards: nobody else stands so exactly there, no matter where it looks.</summary>
    private const float VerySameSpot = 0.02f;
    /// <summary>So close the player is in the same phases, in yards.</summary>
    private const float SamePhaseYards = 100;
    /// <summary>By chance it is not so many times the same.</summary>
    private const int SurelyAlike = 3;
    /// <summary>When each time one of two is chosen, one of them is hardly missing so often.</summary>
    private const int ManySights = 5;
    /// <summary>In yards, for two entries which share other spots surely.</summary>
    private const float NearWay = 3, HighestAbove = 15;
    /// <summary>In percent of the points.</summary>
    private const int SameWay = 90;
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
    /// <param name="areAlike">two entries for the same thing: then one common spot is enough</param>
    public IReadOnlyList<uint> PartnersOf(bool isGameObject, IReadOnlyList<uint> entries, Func<uint, uint, bool> areAlike) => PartnersOf(isGameObject ? ofObjects : ofCreatures, entries, areAlike);

    private static IReadOnlyList<uint> PartnersOf(Dictionary<Pair, int> shared, IReadOnlyList<uint> entries, Func<uint, uint, bool>? areAlike = null)
    {
        return [.. shared.Keys.SelectMany(pair => new[] { pair.Lower, pair.Higher }).Distinct().Where(other => !entries.Contains(other)
            && entries.All(entry => shared.GetValueOrDefault(Pair.Of(entry, other)) is > 0 and var spots && (spots >= SurelyAlike || areAlike?.Invoke(entry, other) == true))).Order()];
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
        var search = new Search(units, spawns, known, siblingsOf, places);
        var shared = places.Count > 0 && places[0].Units[0].IsGameObject ? ofObjects : ofCreatures;
        search.CountPairs(shared);
        foreach (var spot in search.FindSpots())
        {
            if (spot.Spot.IsReplaced)
                shared.Remove(Pair.Of(spot.Spot.Spawn.Entry, spot.Spot.Places[0].Units[0].Entry));
            var isOtherUnseen = search.IsUnseen(spot.Spot.Spawn);
            var complete = spot.Spot.IsNoChoice ? spot.Spot with { IsOtherUnseen = isOtherUnseen } : spot.Spot with { IsOtherUnseen = isOtherUnseen, AlsoThere = search.SpawnsWith(spot.Spot.Spawn, PartnersOf(shared, spot.Spot.Entries)) };
            foreach (var place in spot.Places)
                spotOfPlace[place] = complete;
        }
        AddTurns(search, places, shared);
    }

    /// <summary>The places without a spawn of anybody, on which two take turns.</summary>
    private void AddTurns(Search search, IReadOnlyList<SeenPlace> places, Dictionary<Pair, int> shared)
    {
        var earlier = new Dictionary<SpotCell, List<SeenPlace>>();
        foreach (var place in places.Where(p => !spotOfPlace.ContainsKey(p)))
        {
            var cell = SpotCell.Of(place.Units[0].Map, place.Position);
            var other = cell.Around().SelectMany(c => earlier.GetValueOrDefault(c) ?? []).FirstOrDefault(o => o.Units[0].Entry != place.Units[0].Entry
                && Vector3.Distance(o.Position, place.Position) <= SameSpot && !WereTogether(o.Units, place.Units) && !search.AreTogether(Pair.Of(o.Units[0].Entry, place.Units[0].Entry), 1));
            if (other != null)
            {
                inTurn[place] = other;
                var pair = Pair.Of(other.Units[0].Entry, place.Units[0].Entry);
                shared[pair] = shared.GetValueOrDefault(pair) + 1;
            }
            else if (earlier.TryGetValue(cell, out var there))
                there.Add(place);
            else
                earlier[cell] = [place];
        }
    }

    /// <param name="Spawn">of the database</param>
    /// <param name="Place">where another one was seen</param>
    private readonly record struct Match(OwnedSpot Spawn, SeenPlace Place)
    {
        public uint Entry => Place.Units[0].Entry;
        public Pair Pair => Pair.Of(Spawn.Entry, Entry);
    }

    /// <param name="Spot">of the database</param>
    /// <param name="Places">all on it, also several of one entry</param>
    private readonly record struct FoundSpot(SharedSpot Spot, IReadOnlyList<SeenPlace> Places);

    /// <summary>For all creatures, or all objects.</summary>
    private sealed class Search
    {
        private readonly IReadOnlyList<SniffedObject> units;
        private readonly IReadOnlyList<OwnedSpot> spawns;
        private readonly ILookup<uint, uint> known;
        private readonly Func<SniffedObject, SiblingSpawns> siblingsOf;
        private readonly IReadOnlyList<SeenPlace> places;
        private readonly ILookup<uint, SniffedObject> unitsOfSpawn;
        private readonly ILookup<SpotCell, OwnedSpot> spawnsOfCell;
        private readonly Dictionary<Pair, int> together;
        private readonly List<Match> exact;
        /// <summary>Another one walks the whole path of the creature of the spawn, when that one is not there.</summary>
        private readonly List<Match> onWay;
        /// <summary>How many spots two entries share exactly.</summary>
        private readonly Dictionary<Pair, int> alike;

        public Search(IReadOnlyList<SniffedObject> units, IReadOnlyList<OwnedSpot> spawns, ILookup<uint, uint> known, Func<SniffedObject, SiblingSpawns> siblingsOf, IReadOnlyList<SeenPlace> places)
        {
            this.units = units;
            this.spawns = spawns;
            this.known = known;
            this.siblingsOf = siblingsOf;
            this.places = places;
            unitsOfSpawn = units.Where(u => u.DatabaseGuid != null).ToLookup(u => u.DatabaseGuid!.Value);
            spawnsOfCell = spawns.ToLookup(s => SpotCell.Of(s.Place.Map, s.Position));
            together = FindTogether(units);
            exact = [.. places.Select(p => (Spawn: SpawnAt(p), Place: p)).Where(f => f.Spawn != null).Select(f => new Match(f.Spawn!.Value, f.Place))];
            alike = exact.CountBy(m => m.Pair).ToDictionary();
            exact.RemoveAll(m => AreTogether(m.Pair, alike[m.Pair]));
            onWay = FindOnSameWay();
        }

        public bool IsUnseen(OwnedSpot spawn) => !unitsOfSpawn.Contains(spawn.Guid);

        /// <summary>Both are on one spot at the same time.</summary>
        /// <param name="pair">the two</param>
        /// <param name="apart">so many times only one of them was on a spot</param>
        public bool AreTogether(Pair pair, int apart) => together.TryGetValue(pair, out var times) && Amounts.IsAtLeast(times, times + apart, Together);

        /// <summary>How many spots two entries share, in the sniffs and in the database.</summary>
        public void CountPairs(Dictionary<Pair, int> shared)
        {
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
        }

        /// <summary>The spawns of these entries which stand exactly where this one does.</summary>
        public IReadOnlyList<OwnedSpot> SpawnsWith(OwnedSpot spawn, IReadOnlyList<uint> entries) => entries.Count == 0 ? []
            : [.. SpotCell.Of(spawn.Place.Map, spawn.Position).Around().SelectMany(c => spawnsOfCell[c]).Where(s => s.Guid != spawn.Guid && entries.Contains(s.Entry) && s.PhaseMask == spawn.PhaseMask
                && Equals(s.PhaseId, spawn.PhaseId) && Vector3.Distance(s.Position, spawn.Position) <= SameSpot).DistinctBy(s => s.Entry).OrderBy(s => s.Guid)];

        public IEnumerable<FoundSpot> FindSpots()
        {
            var loose = FindLoose();
            var found = exact.Concat(loose).Concat(onWay).ToList();
            var walkedGuids = onWay.Select(m => m.Spawn.Guid).ToHashSet();
            var looseGuids = loose.Select(m => m.Spawn.Guid).ToHashSet();
            var sights = found.GroupBy(m => m.Pair).ToDictionary(g => g.Key, g => g.Sum(m => m.Place.Units.Count));
            // 0 = one of several. (when each of two has spawns on which the other one was seen, both are right)
            var seenEntries = units.Where(u => u.DatabaseGuid != null).Select(u => u.Entry).Concat(found.Select(m => m.Entry)).Append(0u).ToHashSet();
            var spawnCounts = spawns.CountBy(s => s.Entry).ToDictionary();
            foreach (var ofSpawn in found.GroupBy(m => m.Spawn.Guid))
            {
                var spawn = ofSpawn.First().Spawn;
                var others = ofSpawn.Select(m => m.Place).DistinctBy(p => p.Units[0].Entry).ToList();
                var times = others.Min(p => alike.GetValueOrDefault(Pair.Of(spawn.Entry, p.Units[0].Entry)));
                var isUnique = spawnCounts.GetValueOrDefault(spawn.Entry) == 1 && others.TrueForAll(p => spawnCounts.GetValueOrDefault(p.Units[0].Entry) <= 1);
                var isReplaced = others is [var only] && !seenEntries.Contains(spawn.Entry) && sights[Pair.Of(spawn.Entry, only.Units[0].Entry)] >= ManySights;
                var isLoose = looseGuids.Contains(spawn.Guid);
                var confidence = isReplaced ? ExtractionConfidence.Low : isLoose ? ExtractionConfidence.Medium : times >= SurelyAlike ? ExtractionConfidence.High : isUnique ? ExtractionConfidence.Low : ExtractionConfidence.Medium;
                yield return new FoundSpot(new SharedSpot(spawn, KnownOf(spawn), others, times, confidence, isReplaced, isLoose) { IsSameWay = walkedGuids.Contains(spawn.Guid) }, [.. ofSpawn.Select(m => m.Place)]);
            }
        }

        /// <summary>Two which share many spots exactly share the others, too, where the moving one was not seen exactly at its home.</summary>
        private List<Match> FindLoose()
        {
            var result = new List<Match>();
            var pairs = alike.Where(p => p.Value >= SurelyAlike && !AreTogether(p.Key, p.Value)).Select(p => p.Key).ToHashSet();
            if (pairs.Count == 0)
                return result;
            var used = exact.Concat(onWay).Select(m => m.Spawn.Guid).ToHashSet();
            var onSpot = exact.Concat(onWay).Select(m => m.Place).ToHashSet();
            foreach (var place in places.Where(p => p.Units[0].Moves > 0 && !onSpot.Contains(p)))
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
                result.Add(new Match(spawn, place));
            }
            return result;
        }

        /// <summary>Where it walks depends on the time, so nobody has to see both at one point: all of their paths are the same.</summary>
        private List<Match> FindOnSameWay()
        {
            var result = new List<Match>();
            var onSpot = exact.Select(m => m.Place).ToHashSet();
            var walkers = units.Where(u => u is { DatabaseGuid: not null, Moves: > 0, IsSummon: false, IsPassenger: false }).GroupBy(u => u.DatabaseGuid!.Value).Select(u => u.ToList()).ToList();
            if (walkers.Count == 0)
                return result;
            var spawnOf = spawns.Where(s => unitsOfSpawn.Contains(s.Guid)).DistinctBy(s => s.Guid).ToDictionary(s => s.Guid);
            foreach (var place in places.Where(p => p.Units[0] is { IsGameObject: false, Moves: > 0 } && !onSpot.Contains(p)))
            {
                var item = place.Units[0];
                PatrolPath? path = null;
                foreach (var walker in walkers)
                {
                    if (walker[0].Map != item.Map || walker[0].Entry == item.Entry || !walker.Exists(w => w.Tracks.Exists(t => PatrolPathFinder.DistanceTo(t.Points, place.Position) <= NearWay))
                        || WereTogether(walker, place.Units) || AreTogether(Pair.Of(walker[0].Entry, item.Entry), 1) || !spawnOf.TryGetValue(walker[0].DatabaseGuid!.Value, out var spawn) || KnownOf(spawn).Contains(item.Entry))
                        continue;
                    if ((path ??= PatrolPathFinder.Find(place.Units)) is not { Shape: not PatrolShape.Partial, Confidence: > ExtractionConfidence.Low } own)
                        break;
                    if (PatrolPathFinder.Find(walker) is not { Shape: not PatrolShape.Partial } other || !IsOn(own, other) || !IsOn(other, own))
                        continue;
                    result.Add(new Match(spawn, place));
                    break;
                }
            }
            return result;

            static bool IsOn(PatrolPath one, PatrolPath other) => Amounts.IsAtLeast(one.Points.Count(p => other.DistanceTo(p.Position) <= NearWay), one.Points.Count, SameWay);
        }

        private IReadOnlyList<uint> KnownOf(OwnedSpot spawn) => known.Contains(spawn.Guid) ? [.. known[spawn.Guid].Distinct()] : spawn.Entry != 0 ? [spawn.Entry] : [];

        /// <summary>Whoever is in the phase of the spawn was around, too: it is no other phase then for the player.</summary>
        private bool IsPhaseSeenWith(OwnedSpot spawn, SeenPlace place) => spawns.Any(other => other.Guid != spawn.Guid && other.Place.Map == spawn.Place.Map && other.PhaseMask == spawn.PhaseMask
            && Equals(other.PhaseId, spawn.PhaseId) && Vector3.Distance(other.Position, spawn.Position) <= SamePhaseYards && WereTogether(unitsOfSpawn[other.Guid], place.Units));

        /// <summary>The spawn of somebody else exactly there. null = there is none, or both were there at once</summary>
        private OwnedSpot? SpawnAt(SeenPlace place)
        {
            var item = place.Units[0];
            if (item.Position is not { } at)
                return null;
            var siblings = siblingsOf(item);
            var cameWith = SpawnPhases.FoundFor(item);
            foreach (var spawn in SpotCell.Of(item.Map, at).Around().SelectMany(c => spawnsOfCell[c]))
                if (Vector3.Distance(at, spawn.Position) is <= SameSpot and var yards && (!item.IsGameObject && yards <= VerySameSpot || spawn.Facing is not { } facing || MathF.Abs(MathF.IEEERemainder(facing - item.First.FirstOrientation ?? float.NaN, MathF.Tau)) <= SameFacing)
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
