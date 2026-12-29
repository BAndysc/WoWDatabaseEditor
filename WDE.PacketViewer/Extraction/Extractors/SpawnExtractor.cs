using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services.IdGenerator;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.GameEvents;
using WDE.PacketViewer.Extraction.Looks;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Pools;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;
using WDE.SqlQueryGenerator;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Sniffed creatures and gameobjects without a spawn in the database, and how likely each is a real spawn.</summary>
[AutoRegister]
[SingleInstance]
public class SpawnExtractor : ISniffCandidateExtractor
{
    /// <summary>The preview does not take ids of the user's range, and must not touch a real spawn when it is executed.</summary>
    private const uint PreviewGuid = 4000000000;
    private const uint PreviewPool = 16000000;
    /// <summary>A moving creature this close to a spawn of its entry nobody was matched to is probably that spawn.</summary>
    private const float WanderingDistance = 60;
    /// <summary>Further away is another zone.</summary>
    private const float ZoneYards = 1000;
    /// <summary>Two on the same spot are this close, only the numbers are rounded.</summary>
    private const float SameSpot = 0.1f;
    private const string UnknownRespawn = "The entry has no other spawn: the respawn time is not known, check it";
    /// <summary>The first bit is the phase everybody is in on cores with masks.</summary>
    private const uint NormalPhaseMask = 1;
    /// <summary>The phase everybody is in on newer clients.</summary>
    private const uint DefaultPhase = 169;

    private readonly IIdGeneratorService ids;
    private readonly IQueryGenerator<CreatureSpawnModelEssentials> creatures;
    private readonly IQueryGenerator<GameObjectSpawnModelEssentials> gameObjects;
    private readonly ICreatureEquipmentProvider? equipment;
    private readonly HeldItemNames itemNames;
    private readonly ICachedDatabaseProvider database;
    private readonly SpawnPoolWriter poolWriter;
    private readonly SpawnEventWriter eventWriter;
    private readonly CreatureLookReader lookReader;
    private readonly IQueryGenerator<CreatureAddonUpdate> addons;
    private readonly SpawnPaths paths;
    private readonly SpawnFormationsLoader formations;

    public SpawnExtractor(ICachedDatabaseProvider database, SpawnPoolWriter poolWriter, SpawnEventWriter eventWriter, IIdGeneratorService ids, IQueryGenerator<CreatureSpawnModelEssentials> creatures,
        IQueryGenerator<GameObjectSpawnModelEssentials> gameObjects, IEnumerable<ICreatureEquipmentProvider> equipment, IParameterFactory parameters,
        CreatureLookReader lookReader, IQueryGenerator<CreatureAddonUpdate> addons, IEnumerable<ICreaturePathAttachmentProvider> attachments, SpawnFormationsLoader formations)
    {
        this.database = database;
        this.poolWriter = poolWriter;
        this.eventWriter = eventWriter;
        this.lookReader = lookReader;
        this.formations = formations;
        paths = new SpawnPaths(database, attachments.ToList());
        this.addons = addons;
        itemNames = new HeldItemNames(parameters);
        this.equipment = equipment.FirstOrDefault();
        this.ids = ids;
        this.creatures = creatures;
        this.gameObjects = gameObjects;
    }

    public string Kind => "spawn";
    public string Description => "Creatures and gameobjects without a spawn in the database (summons and wandering duplicates are told apart)";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var matched = context.Creatures.Concat(context.GameObjects).Where(o => o.DatabaseGuid.HasValue)
            .Select(o => (o.IsGameObject, o.DatabaseGuid!.Value)).ToHashSet();
        var shifts = context.Sniffs.Select(s => s.Events.Where(e => e.Type == SniffEventType.PhaseShift).ToList()).ToList();
        SpawnPools? creaturePools = null, gameObjectPools = null;
        var events = await context.SpawnEventsOf(database);
        var looks = new NewSpawnLooks(lookReader, database, context);
        var respawns = new RespawnedSpawns(context.Creatures, context.CreatureSpawns);
        var crowds = new CrowdedPlaces(context.Sniffs.Select(s => s.Events), context.Creatures, context.CreatureSpawns);
        var visitors = new VisitingCreatures(context.Creatures);
        var known = new KnownElsewhere(context.Creatures, context.CreatureSpawns, database, paths, await context.FormationsOf(formations));
        var usualRespawns = new UsualRespawns(database);
        await itemNames.LoadItemsOf(database);
        uint previewIndex = 0;
        foreach (var place in FindPlaces(context, token))
        {
            token.ThrowIfCancellationRequested();
            var pools = place.Units[0].IsGameObject
                ? gameObjectPools ??= await SpawnPools.Load(database, true)
                : creaturePools ??= await SpawnPools.Load(database, false);
            // each has its own: the previews of several can be run together
            result.Add(await Suggest(context, place, matched, Phases(shifts, place.Units[0]), pools, events, looks, respawns, crowds, usualRespawns, visitors, known, previewIndex++));
        }
    }

    /// <summary>The places of the sniffed objects without a spawn, in the order they were seen.</summary>
    private static List<SeenPlace> FindPlaces(SniffExtractionContext context, CancellationToken token)
    {
        var places = new List<SeenPlace>();
        var ofEntry = new Dictionary<(bool isGameObject, uint entry, int map), List<SeenPlace>>();
        foreach (var item in context.Creatures.Concat(context.GameObjects))
        {
            token.ThrowIfCancellationRequested();
            if (item.DatabaseGuid.HasValue || item.IsSummon || item.IsPassenger || !item.WasAlreadyThere || item.Position is not { } position)
                continue;
            if (!ofEntry.TryGetValue((item.IsGameObject, item.Entry, item.Map), out var others))
                others = ofEntry[(item.IsGameObject, item.Entry, item.Map)] = [];
            // a respawn, or the same unit seen again with another guid
            if (SamePlace(others, item, position, context.WanderDistances.CanBeAway(item) > 0) is { } same)
            {
                same.Units.Add(item);
                continue;
            }
            var place = new SeenPlace(position, [item]) { IsTwin = others.Any(o => Vector3.Distance(o.Position, position) <= SameSpot) };
            others.Add(place);
            places.Add(place);
        }
        return places;
    }

    private async Task<SniffCandidate> Suggest(SniffExtractionContext context, SeenPlace place, HashSet<(bool, uint)> matched, List<uint> phases, SpawnPools pools, SpawnEvents events, NewSpawnLooks looks, RespawnedSpawns respawns, CrowdedPlaces crowds, UsualRespawns usualRespawns, VisitingCreatures visitors, KnownElsewhere known, uint previewIndex)
    {
        var item = place.Units[0];
        var area = item.IsGameObject ? null : WanderArea.Of(place.Units);
        var position = area?.Home ?? place.Position;
        var notes = new List<string>();
        var confidence = ExtractionConfidence.High;
        var nearest = NearestFreeSpawn(context, item, place.Position, matched);
        var pool = FindPool(context, item, place.Position, pools);
        if (item.Moves > 0)
        {
            confidence = ExtractionConfidence.Medium;
            notes.Add(area is { } wandered
                ? $"It wandered around up to {wandered.Distance:0} yd: its home is the middle of that"
                : item.First.Spawned ? "It appeared here and walked away" : "It was moving: the first seen position is not its home");
            if (nearest is { Yards: <= WanderingDistance } free)
            {
                confidence = ExtractionConfidence.Low;
                notes.Add($"Probably the spawn {free.Guid}, {free.Yards:0} yd away, which was not seen elsewhere");
            }
            if (!item.IsGameObject && context.EscortedEntries.Contains(item.Entry))
            {
                confidence = ExtractionConfidence.Low;
                notes.Add("The player escorted a creature of the entry: probably another player escorts this one");
            }
        }
        else if (pool == null && InTurnWith(context, item, place.Position) is { } turn)
        {
            confidence = ExtractionConfidence.Medium;
            notes.Add($"Another one was seen {turn:0} yd away, but never both at once: probably they appear in turn, then they need a pool");
        }
        else if (pool == null && item.IsGameObject && database.GetCachedGameObjectTemplate(item.Entry)?.Type == GameobjectType.GatheringNode)
        {
            confidence = ExtractionConfidence.Medium;
            notes.Add("Gathering nodes appear at some of their places in turn: without a pool this one is always there");
        }
        else if (nearest is { Yards: <= WanderingDistance } other)
        {
            confidence = ExtractionConfidence.Medium;
            notes.Add($"The spawn {other.Guid} of the entry, {other.Yards:0} yd away, was not seen: maybe it only has a wrong position");
        }
        if (pool == null && confidence > ExtractionConfidence.Low && respawns.Find(place) is { } earlier)
        {
            confidence = ExtractionConfidence.Low;
            notes.Add($"Probably the spawn {earlier.Guid}, {earlier.Yards:0} yd away, after a respawn: the two were never there at once");
        }
        else if (pool == null && confidence > ExtractionConfidence.Low && crowds.Find(place) is { } crowd)
        {
            confidence = ExtractionConfidence.Low;
            notes.Add($"The database has {crowd.InDatabase} of the entry around the place already, and never more than {crowd.AtOnce} were there at once: rather one of them at another point");
        }
        if (!item.IsGameObject && confidence > ExtractionConfidence.Low && await known.Find(place) is { } reason)
        {
            confidence = ExtractionConfidence.Low;
            notes.Add(reason);
        }
        if (!item.IsGameObject && visitors.Of(item.Entry) is { } visits)
        {
            confidence = ExtractionConfidence.Low;
            notes.Add($"{visits.Left} of the {visits.All} seen ones left without dying: rather a script or an event brings them, a spawn would stay");
        }
        else if (!item.IsGameObject && item.Moves == 0 && !SpawnsOf(context, item).Any())
        {
            confidence = Lower(confidence);
            notes.Add("The entry has no spawn at all: check that no script or event of the server summons it");
        }
        if (item.Sightings.Any(s => s.Info.Spawned))
            notes.Add("It was also seen appearing (a respawn, or a script spawns it)");

        var siblings = item.IsGameObject
            ? SiblingSpawns.Of(context.GameObjectSpawns.Of(item.Entry), item.Map)
            : SiblingSpawns.Of(context.CreatureSpawns[item.Entry], item.Map);
        if (siblings.Respawn == null && !item.IsGameObject && await usualRespawns.Of(item.Entry, item.Map) is { } usualRespawn)
        {
            siblings = siblings with { Respawn = usualRespawn };
            notes.Add($"The entry has no other spawn: it gets the respawn time which creatures of its rank usually have on the map ({usualRespawn}), check it");
        }
        phases = ChoosePhases(context, item, phases, siblings, notes);
        if (phases.Count > 1 && confidence == ExtractionConfidence.High)
            confidence = ExtractionConfidence.Medium;
        if (place.IsTwin || HasSpawnOnTheSpot(context, item, place.Position))
        {
            confidence = ExtractionConfidence.Low;
            notes.Add("Another one stood on exactly the same spot at the same time: probably a script adds it, or it is of another phase");
        }

        if (NearestSibling(context, item, place.Position) is { } far && far > ZoneYards && context.AgeOf(item) is { IsNewer: true } age)
        {
            confidence = age.IsOtherWorld(item.Map) ? ExtractionConfidence.Low : Lower(confidence);
            notes.Add($"The nearest spawn of the entry is {far:0} yd away: maybe it is only there since a later expansion, the sniff is of a {age.Client}.x client");
        }

        var row = await FindRow(context, place, area, siblings, notes);
        if (pool is { } found)
            notes.Add(found.Note);
        var ofEvents = events.UsualOf(item.IsGameObject, SpawnsOf(context, item).Select(s => s.Guid));
        if (ofEvents.Count > 0)
            notes.Add(events.Describe(ofEvents));
        var look = item.IsGameObject ? null : await looks.Of(place.Units);
        if (look != null)
            notes.Add(looks.NoteOf(look));
        return new SniffCandidate
        {
            Id = $"spawn:{item.GuidString}", Kind = Kind, Entry = item.Entry, SniffGuids = new List<string> { item.GuidString },
            Packets = new List<int> { item.First.FirstPacket }, Notes = notes, Confidence = confidence,
            Title = $"{(item.IsGameObject ? "Gameobject" : "Creature")} {item.Name} ({item.Entry}) is not in the database ({position.X:0} {position.Y:0} {position.Z:0}, map {item.Map})",
            Details = new { map = item.Map, x = position.X, y = position.Y, z = position.Z, o = item.First.FirstOrientation, phases, wanderDistance = item.IsGameObject ? null : (float?)row.WanderDistance },
            CreateQuery = execute => CreateQuery(item, position, phases, row, pool, ofEvents,
                look == null ? null : guid => looks.UpdateOf(look, guid, $"{item.Name} ({item.Entry})"), execute ? null : previewIndex),
            Preview = MakePreview(item, position, phases)
        };
    }

    private static ExtractionConfidence Lower(ExtractionConfidence confidence) =>
        confidence == ExtractionConfidence.High ? ExtractionConfidence.Medium : ExtractionConfidence.Low;

    /// <summary>How far away the entry is on the map, null = it is not on the map.</summary>
    private static float? NearestSibling(SniffExtractionContext context, SniffedObject item, Vector3 position) =>
        SpawnsOf(context, item).Where(s => s.Map == item.Map).Select(s => (float?)Vector3.Distance(s.Position, position)).Min();

    private static IEnumerable<PlacedSpawn> SpawnsOf(SniffExtractionContext context, SniffedObject item) => item.IsGameObject
        ? context.GameObjectSpawns.Of(item.Entry).Select(s => new PlacedSpawn(s.Guid, s.Map, new Vector3(s.X, s.Y, s.Z)))
        : context.CreatureSpawns[item.Entry].Select(s => new PlacedSpawn(s.Guid, s.Map, new Vector3(s.X, s.Y, s.Z)));

    /// <summary>What chooses if the spawn is there. null = it always is.</summary>
    private static SpawnPoolPlan? FindPool(SniffExtractionContext context, SniffedObject item, Vector3 position, SpawnPools pools)
    {
        var all = item.IsGameObject ? context.GameObjects : context.Creatures;
        return SpawnPoolPlan.Find(pools, SpawnsOf(context, item), item.Map, position,
            guid => all.Any(o => o.DatabaseGuid == guid && SniffExtractionContext.Overlap(o, item)));
    }

    /// <summary>The columns besides the place.</summary>
    private readonly record struct SpawnRow(SiblingSpawns Siblings, float WanderDistance, int EquipmentId);

    private async Task<SpawnRow> FindRow(SniffExtractionContext context, SeenPlace place, WanderArea? area, SiblingSpawns siblings, List<string> notes)
    {
        if (siblings.Respawn == null)
            notes.Add(UnknownRespawn);
        var item = place.Units[0];
        return item.IsGameObject
            ? new SpawnRow(siblings, 0, 0)
            : new SpawnRow(siblings, FindWanderDistance(context.WanderDistances, place, area, siblings, notes), await FindEquipment(item, siblings, notes));
    }

    /// <summary>The phases the spawn can be of, as far as they can be told apart.</summary>
    private static List<uint> ChoosePhases(SniffExtractionContext context, SniffedObject item, List<uint> phases, SiblingSpawns siblings, List<string> notes)
    {
        if (phases.Count == 0)
            return phases;
        var seen = FoundPhases(item) != null
            ? $"It appeared or disappeared together with phase {string.Join(", ", phases)}"
            : $"The player was in phase {string.Join(", ", phases)}";
        if (context.HasPhaseMasks)
        {
            notes.Add(seen + (siblings.PhaseMask is { } mask
                ? $". The core has masks instead: it gets {mask} like the other spawns of the entry"
                : ". The core has masks instead: choose one, it gets the normal phase"));
            return [];
        }
        if (phases.Count > 1 && siblings.PhaseId is { } usual && phases.Contains(usual))
        {
            notes.Add($"{seen}: it gets {usual} like the other spawns of the entry");
            return [usual];
        }
        notes.Add(phases.Count == 1 ? seen
            : FoundPhases(item) != null ? $"{seen}: choose one"
            : $"{seen}. It didn't come or go with one of them: choose one, or maybe it has none");
        return phases;
    }

    /// <summary>0 = it stands.</summary>
    private static float FindWanderDistance(SeenWanderDistances others, SeenPlace place, WanderArea? area, SiblingSpawns siblings, List<string> notes)
    {
        if (area is { } seen)
            return others.Settle(place.Units[0], seen.Distance, place.Units.Sum(u => u.Moves), notes);
        var moves = place.Units.Sum(u => u.Moves);
        // with more it walks, but not at random: a path, when one can be seen
        if (moves >= WanderArea.MinMoves && (siblings.WanderDistance == null || PatrolPathFinder.Find([.. place.Units.SelectMany(u => u.Tracks)]) is { Confidence: > ExtractionConfidence.Low }) || (siblings.WanderDistance ?? (moves > 0 ? others.Of(place.Units[0]) : null)) is not { } usual)
            return 0;
        notes.Add($"It wanders up to {usual:0.#} yd like most other spawns of the entry, {(moves >= WanderArea.MinMoves ? "its own moves tell too little" : "it was not seen long enough")}");
        return usual;
    }

    /// <summary>The set with the things it held.</summary>
    private async Task<int> FindEquipment(SniffedObject item, SiblingSpawns siblings, List<string> notes)
    {
        if (equipment is not { Rules.HasManySets: true })
            return 0;
        if (item.First.Look is not { } look)
            return siblings.EquipmentId ?? 0;
        if (look.Equipment.IsEmpty)
            return 0;
        var sets = await equipment.GetSets(item.Entry);
        foreach (var (id, items) in sets)
            if (items == look.Equipment)
                return (int)id;
        if (itemNames.Exist(look.Equipment))
            notes.Add("What it holds is not in the database: apply the suggestion of its equipment as well");
        // it held something, so rather a wrong set than nothing
        return siblings.EquipmentId ?? (sets.Count > 0 ? (int)sets[0].Id : 0);
    }

    /// <summary>The closest place whose creature this one can be. The ones of a pack stand close together, but they are
    /// there at the same time. One which wanders can come back anywhere where the other one walked.</summary>
    public static SeenPlace? SamePlace(List<SeenPlace> places, SniffedObject item, Vector3 position, bool wanders = false)
    {
        SeenPlace? best = null;
        var bestDistance = SniffExtractionContext.MatchDistance;
        foreach (var place in places)
        {
            var distance = Vector3.Distance(place.Position, position);
            if (wanders)
                foreach (var track in place.Units.SelectMany(u => u.Tracks))
                    distance = Math.Min(distance, PatrolPathFinder.DistanceTo(track.Points, position));
            if (distance > bestDistance || place.Units.Any(u => SniffExtractionContext.Overlap(u, item)))
                continue;
            best = place;
            bestDistance = distance;
        }
        return best;
    }

    /// <param name="Guid">of a spawn which was not seen</param>
    /// <param name="Yards">from what was seen</param>
    private readonly record struct FreeSpawn(uint Guid, float Yards);

    private static FreeSpawn? NearestFreeSpawn(SniffExtractionContext context, SniffedObject item, Vector3 position, HashSet<(bool, uint)> matched)
    {
        return SpawnsOf(context, item).Where(s => s.Map == item.Map && !matched.Contains((item.IsGameObject, s.Guid)))
            .Select(s => (FreeSpawn?)new FreeSpawn(s.Guid, Vector3.Distance(position, s.Position))).MinBy(s => s!.Value.Yards);
    }

    /// <summary>How far away another object of the entry was, which was never there together with this one. null = there is none: so
    /// close to each other both would have been seen.</summary>
    private static float? InTurnWith(SniffExtractionContext context, SniffedObject item, Vector3 position)
    {
        if (!item.IsGameObject)
            return null;
        float? nearest = null;
        foreach (var other in context.GameObjects)
        {
            if (other.Entry != item.Entry || other.Map != item.Map || other.IsSummon || other.Position is not { } at)
                continue;
            var distance = Vector3.Distance(at, position);
            if (distance is <= SniffExtractionContext.MatchDistance or > WanderingDistance)
                continue;
            if (SniffExtractionContext.Overlap(other, item))
                return null;
            nearest = Math.Min(nearest ?? distance, distance);
        }
        return nearest;
    }

    private static bool HasSpawnOnTheSpot(SniffExtractionContext context, SniffedObject item, Vector3 position)
    {
        var seenPhases = FoundPhases(item);
        bool IsThere(int map, float x, float y, float z, SmallReadOnlyList<int>? phases) => map == item.Map &&
            Vector3.Distance(position, new Vector3(x, y, z)) <= SameSpot && SniffExtractionContext.PhasePenalty(seenPhases, phases) == 0;
        return item.IsGameObject
            ? context.GameObjectSpawns.Of(item.Entry).Any(s => IsThere(s.Map, s.X, s.Y, s.Z, s.PhaseId))
            : context.CreatureSpawns[item.Entry].Any(s => IsThere(s.Map, s.X, s.Y, s.Z, s.PhaseId));
    }

    private static List<uint>? FoundPhases(SniffedObject item) =>
        item.Sightings.Select(s => s.Info.Phases).Where(p => p != null).MinBy(p => p!.Count);

    private static List<uint> Phases(List<List<SniffEvent>> shifts, SniffedObject item)
    {
        if (FoundPhases(item) is { } found)
            return found;
        var (sniff, info) = item.Sightings[0];
        var shift = shifts[sniff].LastOrDefault(e => e.Packet <= info.FirstPacket);
        return shift?.Phases?.Where(p => p != 0 && p != DefaultPhase).Distinct().ToList() ?? new List<uint>();
    }

    private static float Orientation(SniffedObject item) =>
        item.First.FirstOrientation ?? (item.IsGameObject && item.First.Rotation is { } r ? 2 * MathF.Atan2(r[2], r[3]) : 0);

    private static SniffPreview MakePreview(SniffedObject item, Vector3 position, List<uint> phases)
    {
        Quaternion? rotation = item.IsGameObject && item.First.Rotation is { } r ? new Quaternion(r[0], r[1], r[2], r[3]) : null;
        return new SniffPreview.Spawn(item.Map, item.Entry, !item.IsGameObject, position, Orientation(item), rotation, phases.Count == 1 ? phases[0] : null);
    }

    private async Task<IQuery?> CreateQuery(SniffedObject item, Vector3 position, List<uint> phases, SpawnRow row, SpawnPoolPlan? pool, IReadOnlyList<short> events, Func<uint, CreatureAddonUpdate>? addonOf, uint? previewIndex)
    {
        var guid = PreviewGuid + previewIndex ?? (uint)await ids.GetNext(item.IsGameObject ? new GameObjectGuidIdType { Entry = item.Entry } : new CreatureGuidIdType { Entry = item.Entry });
        var phaseId = phases.Count == 1 ? new SmallReadOnlyList<uint>(phases[0]) : default;

        var query = Queries.BeginTransaction(DataDatabaseType.World);
        if (item.IsGameObject)
        {
            var rotation = item.First.Rotation;
            var orientation = Orientation(item);
            var spawn = new GameObjectSpawnModelEssentials
            {
                Guid = guid, Entry = item.Entry, Map = item.Map, SpawnMask = row.Siblings.SpawnMask ?? SiblingSpawns.FirstDifficulty, Difficulties = row.Siblings.Difficulties, PhaseMask = row.Siblings.PhaseMask ?? NormalPhaseMask, PhaseId = phaseId,
                X = position.X, Y = position.Y, Z = position.Z, O = orientation, Respawn = row.Siblings.Respawn,
                Rotation0 = rotation?[0] ?? 0, Rotation1 = rotation?[1] ?? 0,
                Rotation2 = rotation?[2] ?? MathF.Sin(orientation / 2), Rotation3 = rotation?[3] ?? MathF.Cos(orientation / 2),
                State = item.First.GameObjectState ?? 1, AnimProgress = 100, __comment = item.Name
            };
            query.Add(gameObjects.TryDelete(spawn));
            query.Add(gameObjects.TryInsert(spawn));
        }
        else
        {
            var spawn = new CreatureSpawnModelEssentials
            {
                Guid = guid, Entry = item.Entry, Map = item.Map, SpawnMask = row.Siblings.SpawnMask ?? SiblingSpawns.FirstDifficulty, Difficulties = row.Siblings.Difficulties, PhaseMask = row.Siblings.PhaseMask ?? NormalPhaseMask, PhaseId = phaseId,
                X = position.X, Y = position.Y, Z = position.Z, O = Orientation(item),
                Respawn = row.Siblings.Respawn, EquipmentId = row.EquipmentId, WanderDistance = row.WanderDistance,
                MovementType = row.WanderDistance > 0 ? MovementType.Random : MovementType.Idle, __comment = item.Name
            };
            query.Add(creatures.TryDelete(spawn));
            query.Add(creatures.TryInsert(spawn));
        }
        if (addonOf != null)
            query.Add(addons.TryUpdate(addonOf(guid)));
        if (pool is { } plan)
            await poolWriter.Write(query, plan, new NewPoolMember(guid, item.IsGameObject, item.Name ?? item.Entry.ToString()), PreviewPool + previewIndex);
        eventWriter.Write(query, events, guid, item.IsGameObject);
        return query.Close();
    }
}

/// <summary>A place where one creature or object was seen: the unit, and the ones which came after it.</summary>
public sealed record SeenPlace(Vector3 Position, List<SniffedObject> Units)
{
    /// <summary>Another one of the entry was there at the same time, on the same spot.</summary>
    public bool IsTwin { get; init; }
}
