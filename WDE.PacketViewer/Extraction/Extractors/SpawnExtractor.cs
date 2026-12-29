using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.DBC;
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
    /// <summary>The preview does not take ids of the user's range, and must not touch a real spawn when it is executed. (Ten times as much is the id of a path)</summary>
    private const uint PreviewGuid = 400_000_000;
    private const uint PreviewPool = 16000000;
    private const string UnknownRespawn = "The entry has no other spawn: the respawn time is not known, check it";
    /// <summary>The first bit is the phase everybody is in on cores with masks.</summary>
    private const uint NormalPhaseMask = 1;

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
    private readonly IQueryGenerator<CreatureMovementUpdate> movement;
    private readonly IPhaseStore phaseStore;
    private readonly InvisibilityDetection invisibility;
    private readonly IScriptedSummonsProvider? summons;
    private readonly PatrolPathWriter pathWriter;
    private readonly ISharedSpawnProvider? sharedSpawns;

    public SpawnExtractor(ICachedDatabaseProvider database, SpawnPoolWriter poolWriter, SpawnEventWriter eventWriter, IIdGeneratorService ids, IQueryGenerator<CreatureSpawnModelEssentials> creatures,
        IQueryGenerator<GameObjectSpawnModelEssentials> gameObjects, IEnumerable<ICreatureEquipmentProvider> equipment, IParameterFactory parameters,
        CreatureLookReader lookReader, IQueryGenerator<CreatureAddonUpdate> addons, IEnumerable<ICreaturePathAttachmentProvider> attachments, SpawnFormationsLoader formations,
        IQueryGenerator<CreatureMovementUpdate> movement, IPhaseStore phaseStore, InvisibilityDetection invisibility, IEnumerable<IScriptedSummonsProvider> summons, PatrolPathWriter pathWriter,
        IEnumerable<ISharedSpawnProvider> sharedSpawns)
    {
        this.sharedSpawns = sharedSpawns.FirstOrDefault();
        this.pathWriter = pathWriter;
        this.invisibility = invisibility;
        this.summons = summons.FirstOrDefault();
        this.phaseStore = phaseStore;
        this.movement = movement;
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
    public string Description => "Creatures and gameobjects without a spawn in the database, and spawns of creatures at a wrong position (summons and wandering duplicates are told apart)";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        SpawnPools? creaturePools = null, gameObjectPools = null;
        var places = FindPlaces(context, token);
        var spots = await SharedSpots.Find(context.Creatures, context.CreatureSpawns, database, places);
        var known = new KnownElsewhere(context.Creatures, context.CreatureSpawns, spots, paths, await context.FormationsOf(formations));
        var misplaced = new MisplacedSpawns(context.Creatures, context.CreatureSpawns, places);
        var knowledge = new Knowledge(new SpawnDoubts(context, database, known, invisibility, summons == null ? ScriptedSummons.None : await summons.Load()), new SpawnPhases(context, phaseStore), await context.SpawnEventsOf(database),
            new NewSpawnLooks(lookReader, database, context), new UsualRespawns(database), misplaced, new NewSpawnPaths(context, pathWriter), spots);
        await itemNames.LoadItemsOf(database);
        uint previewIndex = 0;
        foreach (var place in places)
        {
            token.ThrowIfCancellationRequested();
            var pools = place.Units[0].IsGameObject
                ? gameObjectPools ??= await SpawnPools.Load(database, true)
                : creaturePools ??= await SpawnPools.Load(database, false);
            if (sharedSpawns != null && FindSpot(place, pools, knowledge) is { } spot && !(spot.Entries.Count > sharedSpawns.MostEntries))
            {
                // one row for all which appear there
                if (spot.Places[0] == place)
                    result.Add(await SuggestShare(spot, sharedSpawns));
                continue;
            }
            // each has its own: the previews of several can be run together
            result.Add(await Suggest(context, place, knowledge, pools, previewIndex++));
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
            var place = new SeenPlace(position, [item]) { IsTwin = others.Any(o => Vector3.Distance(o.Position, position) <= SpawnDoubts.SameSpot) };
            others.Add(place);
            places.Add(place);
        }
        return places;
    }

    /// <summary>What is known about all spawns.</summary>
    /// <param name="Doubts">whether something is a spawn at all</param>
    /// <param name="Phases">in which phases it can be</param>
    /// <param name="Events">which of the spawns in the database are only there in an event</param>
    /// <param name="Looks">for the addon rows</param>
    /// <param name="Respawns">the usual times</param>
    /// <param name="Misplaced">spawns which only have a wrong position</param>
    /// <param name="Paths">the paths which are added with the spawns</param>
    /// <param name="Spots">where the database has another creature</param>
    private sealed record Knowledge(SpawnDoubts Doubts, SpawnPhases Phases, SpawnEvents Events, NewSpawnLooks Looks, UsualRespawns Respawns, MisplacedSpawns Misplaced, NewSpawnPaths Paths, SharedSpots Spots);

    private async Task<SniffCandidate> Suggest(SniffExtractionContext context, SeenPlace place, Knowledge knowledge, SpawnPools pools, uint previewIndex)
    {
        var (doubts, seenPhases, events, looks, usualRespawns, misplaced, newPaths, _) = knowledge;
        var item = place.Units[0];
        var area = item.IsGameObject ? null : WanderArea.Of(place.Units);
        var position = area?.Home ?? place.Position;
        var pool = FindPool(context, item, place.Position, pools);
        // (one pool for all of them: when it is there the others join it)
        var spot = pool == null && sharedSpawns == null && FindSpot(place, pools, knowledge) is { } shared && shared.Places[0] == place && pools.Of(shared.Spawn.Guid) == null ? shared : null;
        if (spot != null)
            pool = SpawnPoolPlan.ForSpotOf(new PlacedSpawn(spot.Spawn.Guid, spot.Spawn.Map, new Vector3(spot.Spawn.X, spot.Spawn.Y, spot.Spawn.Z)), NamesOf(spot));
        var walkedBefore = newPaths.SameWalker(place);
        var path = newPaths.Of(place, area);
        var verdict = await doubts.Judge(place, area, pool, path?.Path);
        if (spot != null)
            verdict.AtMost(spot.Confidence, spot.Note);
        if (walkedBefore != null)
            verdict.AtMost(ExtractionConfidence.Low, $"It walks the path of the one of the suggestion at {walkedBefore.Position.X:0} {walkedBefore.Position.Y:0}, and the two were never seen at once: probably it is the same one");
        if (pool == null && !item.IsGameObject && !verdict.IsDoubtful && misplaced.Find(place) is { } moved && events.UsualOf(false, [moved.Spawn.Guid]).Count == 0)
            return SuggestMove(place, moved);
        var notes = verdict.Notes;
        if (item.Sightings.Any(s => s.Info.Spawned))
            notes.Add("It was also seen appearing (a respawn, or a script spawns it)");

        if (path != null)
        {
            verdict.AtMost(path.Path.Confidence);
            notes.AddRange(newPaths.NotesOf(path, item.Entry));
        }

        var siblings = item.IsGameObject
            ? SiblingSpawns.Of(context.GameObjectSpawns.Of(item.Entry), item.Map)
            : SiblingSpawns.Of(context.CreatureSpawns[item.Entry], item.Map);
        if (siblings.Respawn == null && !item.IsGameObject && await usualRespawns.Of(item.Entry, item.Map) is { } usualRespawn)
        {
            siblings = siblings with { Respawn = usualRespawn };
            notes.Add($"The entry has no other spawn: it gets the respawn time which creatures of its rank usually have on the map ({usualRespawn}), check it");
        }
        List<uint> phases;
        if (siblings.PhaseMask == null && context.HasPhaseMasks && seenPhases.UsualMaskAround(item, place.Position) is { } maskAround and not NormalPhaseMask)
        {
            phases = [];
            siblings = siblings with { PhaseMask = maskAround };
            notes.Add($"The spawns of the entry don't tell its phase: it gets the mask {maskAround} like most seen spawns around it");
        }
        else
            phases = ChoosePhases(context, place, seenPhases, siblings, notes);
        if (phases.Count > 1)
            verdict.AtMost(ExtractionConfidence.Medium);
        doubts.JudgeSpot(place, verdict);

        var row = await FindRow(context, place, area, siblings, notes);
        if (pool is { } found)
            notes.Add(found.Note);
        var ofEvents = events.UsualOf(item.IsGameObject, context.SpawnsOf(item).Select(s => s.Guid));
        if (ofEvents.Count > 0)
            notes.Add(events.Describe(ofEvents));
        var look = item.IsGameObject ? null : await looks.Of(place.Units);
        if (look != null)
            notes.Add(looks.NoteOf(look));
        return new SniffCandidate
        {
            Id = $"spawn:{item.GuidString}", Kind = Kind, Entry = item.Entry, SniffGuids = new List<string> { item.GuidString },
            Packets = new List<int> { item.First.FirstPacket }, Notes = notes, Confidence = verdict.Confidence,
            Title = spot != null ? TitleOf(spot, [item]) : $"{(item.IsGameObject ? "Gameobject" : "Creature")} {item.Name} ({item.Entry}) is not in the database ({position.X:0} {position.Y:0} {position.Z:0}, map {item.Map})",
            Details = new { map = item.Map, x = position.X, y = position.Y, z = position.Z, o = item.First.FirstOrientation, phases, wanderDistance = item.IsGameObject ? null : (float?)row.WanderDistance },
            CreateQuery = execute => CreateQuery(item, position, phases, row, pool, ofEvents,
                look == null ? null : guid => looks.UpdateOf(look, guid, $"{item.Name} ({item.Entry})"), path == null ? null : (spawn, hasAddon) => newPaths.Write(path, spawn, item.Name, hasAddon), execute ? null : previewIndex),
            Preview = MakePreview(item, position, phases)
        };
    }

    /// <summary>The spawn is there, only somewhere else.</summary>
    private SniffCandidate SuggestMove(SeenPlace place, MisplacedSpawn moved)
    {
        var (item, position) = (place.Units[0], place.Position);
        var spawn = moved.Spawn;
        return new SniffCandidate
        {
            Id = $"spawn:{item.GuidString}", Kind = Kind, Entry = item.Entry, DatabaseGuid = spawn.Guid, SniffGuids = [item.GuidString], Packets = [item.First.FirstPacket],
            Confidence = moved.IsOnly ? ExtractionConfidence.High : ExtractionConfidence.Medium,
            Title = $"{item.Name} ({item.Entry}) stands {moved.Yards:0} yd away from its spawn ({position.X:0} {position.Y:0} {position.Z:0}, map {item.Map})",
            Notes =
            [
                moved.IsOnly ? $"The spawn {spawn.Guid} is the only one of the entry on the map, and never two were seen at once: it is moved there"
                    : $"The spawn {spawn.Guid} of the entry was not seen, and this one has none: rather it has a wrong position, so it is moved there. If both exist (the other one was dead), add a new spawn instead"
            ],
            Details = new { map = item.Map, x = position.X, y = position.Y, z = position.Z, o = item.First.FirstOrientation, inDatabase = new { x = spawn.X, y = spawn.Y, z = spawn.Z, o = spawn.O } },
            CreateQuery = _ => Task.FromResult<IQuery?>(movement.TryUpdate(new CreatureMovementUpdate
            {
                Guid = spawn.Guid, MovementType = spawn.MovementType, WanderDistance = spawn.WanderDistance, Position = position, Orientation = item.First.FirstOrientation, Comment = item.Name
            }))
        };
    }

    /// <summary>The spot of the place, when nothing in the database chooses what is there already.</summary>
    private static SharedSpot? FindSpot(SeenPlace place, SpawnPools pools, Knowledge knowledge) =>
        knowledge.Spots.Of(place) is { } spot && pools.At(place.Units[0].Map, place.Position) == null && knowledge.Events.UsualOf(false, [spot.Spawn.Guid]).Count == 0 ? spot : null;

    private string NameOf(uint entry) => $"{database.GetCachedCreatureTemplate(entry)?.Name} ({entry})";

    private string NamesOf(SharedSpot spot) => string.Join(" / ", spot.Entries.Select(NameOf));

    private string TitleOf(SharedSpot spot, IEnumerable<SniffedObject> added) =>
        $"{string.Join(", ", added.Select(a => NameOf(a.Entry)))} can appear at the spawn {spot.Spawn.Guid} of {string.Join(", ", spot.Known.Select(NameOf))} ({spot.Spawn.X:0} {spot.Spawn.Y:0} {spot.Spawn.Z:0}, map {spot.Spawn.Map})";

    /// <summary>The spawn is there, only what appears on it is not complete.</summary>
    private async Task<SniffCandidate> SuggestShare(SharedSpot spot, ISharedSpawnProvider provider)
    {
        var (spawn, units) = (spot.Spawn, spot.Places.Select(p => p.Units[0]).ToList());
        var item = units[0];
        var notes = new List<string> { spot.Note };
        // (the number of the set counts for all of them)
        if (spawn.EquipmentId > 0 && equipment is { Rules.HasManySets: true })
            foreach (var unit in units)
                if ((await equipment.GetSets(unit.Entry)).All(s => s.Id != spawn.EquipmentId))
                    notes.Add($"The spawn has the equipment set {spawn.EquipmentId}, and {unit.Name} ({unit.Entry}) has none with this number");
        return new SniffCandidate
        {
            Id = $"spawn:{item.GuidString}", Kind = Kind, Entry = item.Entry, DatabaseGuid = spawn.Guid, SniffGuids = [.. units.Select(u => u.GuidString)], Packets = [.. units.Select(u => u.First.FirstPacket)],
            Confidence = spot.Confidence, Notes = notes,
            Title = TitleOf(spot, units),
            Details = new { map = spawn.Map, x = spawn.X, y = spawn.Y, z = spawn.Z, entries = spot.Entries },
            CreateQuery = _ => Task.FromResult<IQuery?>(provider.Share(spawn.Guid, spot.Entries, NamesOf(spot))),
            Preview = MakePreview(item, spot.Places[0].Position, [])
        };
    }

    /// <summary>What chooses if the spawn is there. null = it always is.</summary>
    private static SpawnPoolPlan? FindPool(SniffExtractionContext context, SniffedObject item, Vector3 position, SpawnPools pools)
    {
        var all = item.IsGameObject ? context.GameObjects : context.Creatures;
        return SpawnPoolPlan.Find(pools, context.SpawnsOf(item), item.Map, position,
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
    private static List<uint> ChoosePhases(SniffExtractionContext context, SeenPlace place, SpawnPhases seenPhases, SiblingSpawns siblings, List<string> notes)
    {
        var item = place.Units[0];
        // the player has the phase everywhere: only what comes and goes with one is of it
        var cameWithPhase = SpawnPhases.FoundFor(item) != null;
        if (!cameWithPhase && !context.HasPhaseMasks)
        {
            if (siblings.PhaseId is { } same)
                return same != 0 ? [same] : [];
            if (seenPhases.UsualAround(item, place.Position) is { } around)
            {
                if (around != 0)
                    notes.Add($"It gets the phase {around} like most spawns around it");
                return around != 0 ? [around] : [];
            }
        }
        var phases = seenPhases.Of(item);
        if (phases.Count == 0)
            return phases;
        var seen = cameWithPhase
            ? $"It appeared or disappeared together with phase {string.Join(", ", phases)}"
            : $"The player was in phase {string.Join(", ", phases)}";
        if (context.HasPhaseMasks)
        {
            // most of a zone is in the phase which the player has there: that alone tells nothing
            if (!cameWithPhase && siblings.PhaseMask == NormalPhaseMask)
                return [];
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
            : cameWithPhase ? $"{seen}: choose one"
            : $"{seen}. It didn't come or go with one of them: choose one, or maybe it has none");
        return phases;
    }

    /// <summary>0 = it stands.</summary>
    private static float FindWanderDistance(SeenWanderDistances others, SeenPlace place, WanderArea? area, SiblingSpawns siblings, List<string> notes)
    {
        if (area is { } seen)
            return others.Settle(place.Units[0], seen.Distance, place.Units.Sum(u => u.Moves), notes);
        var moves = place.Units.Sum(u => u.Moves);
        // e.g. ready to fight, or at work: one which wanders does not stand like that
        if (moves == 0 && place.Units.Exists(u => u.First.State?.Emotes.Usual > 0))
            return 0;
        // with more it walks, but not at random: a path, when one can be seen
        if (moves >= WanderArea.MinMoves && (siblings.WanderDistance == null || PatrolPathFinder.Find(place.Units) is { Confidence: > ExtractionConfidence.Low }) || (siblings.WanderDistance ?? (moves > 0 ? others.Of(place.Units[0]) : null)) is not { } usual)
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

    private static float Orientation(SniffedObject item) =>
        item.First.FirstOrientation ?? (item.IsGameObject && item.First.Rotation is { } r ? 2 * MathF.Atan2(r[2], r[3]) : 0);

    private static SniffPreview MakePreview(SniffedObject item, Vector3 position, List<uint> phases)
    {
        Quaternion? rotation = item.IsGameObject && item.First.Rotation is { } r ? new Quaternion(r[0], r[1], r[2], r[3]) : null;
        return new SniffPreview.Spawn(item.Map, item.Entry, !item.IsGameObject, position, Orientation(item), rotation, phases.Count == 1 ? phases[0] : null);
    }

    private async Task<IQuery?> CreateQuery(SniffedObject item, Vector3 position, List<uint> phases, SpawnRow row, SpawnPoolPlan? pool, IReadOnlyList<short> events, Func<uint, CreatureAddonUpdate>? addonOf,
        Func<ICreature, bool, Task<IQuery?>>? pathOf, uint? previewIndex)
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
        if (pathOf != null)
            query.Add(await pathOf(new NewCreature(guid, item, position), addonOf != null));
        if (pool is { } plan)
            await poolWriter.Write(query, plan, new NewPoolMember(guid, item.IsGameObject, item.Name ?? item.Entry.ToString()), PreviewPool + previewIndex);
        eventWriter.Write(query, events, guid, item.IsGameObject);
        return query.Close();
    }
}
