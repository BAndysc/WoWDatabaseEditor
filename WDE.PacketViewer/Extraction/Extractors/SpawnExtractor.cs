using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.Parameters;
using WDE.Common.Utils;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Drafts;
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
    private const string UnknownRespawn = "The entry has no other spawn: the respawn time is not known, check it";

    private readonly ICreatureEquipmentProvider? equipment;
    private readonly HeldItemNames itemNames;
    private readonly ICachedDatabaseProvider database;
    private readonly CreatureLookReader lookReader;
    private readonly SpawnPaths paths;
    private readonly ScriptedPaths scripts;
    private readonly SpawnFormationsLoader formations;
    private readonly IQueryGenerator<CreatureMovementUpdate> movement;
    private readonly IPhaseStore phaseStore;
    private readonly InvisibilityDetection invisibility;
    private readonly IScriptedSummonsProvider? summons;
    private readonly PatrolPathWriter pathWriter;
    private readonly SharedSpotSuggestions sharedSpots;
    private readonly NewSpawnWriter writer;
    private readonly ISpawnPhaseProvider? phaseWriter;
    private readonly UnseenSpawns unseen;

    public SpawnExtractor(ICachedDatabaseProvider database, IEnumerable<ICreatureEquipmentProvider> equipment, IParameterFactory parameters, CreatureLookReader lookReader,
        IEnumerable<ICreaturePathAttachmentProvider> attachments, SpawnFormationsLoader formations, IQueryGenerator<CreatureMovementUpdate> movement, IPhaseStore phaseStore,
        InvisibilityDetection invisibility, IEnumerable<IScriptedSummonsProvider> summons, PatrolPathWriter pathWriter, SharedSpotSuggestions sharedSpots, NewSpawnWriter writer,
        IEnumerable<ISmartScriptDialect> dialects, IEnumerable<ICastsOfOtherScriptsProvider> otherScripts, IEnumerable<ISpawnPhaseProvider> spawnPhases)
    {
        phaseWriter = spawnPhases.FirstOrDefault(p => p.PhaseIdColumn != null);
        scripts = new ScriptedPaths(database, dialects.FirstOrDefault(), otherScripts.FirstOrDefault());
        this.sharedSpots = sharedSpots;
        this.writer = writer;
        unseen = new UnseenSpawns(database, writer);
        this.pathWriter = pathWriter;
        this.invisibility = invisibility;
        this.summons = summons.FirstOrDefault();
        this.phaseStore = phaseStore;
        this.movement = movement;
        this.database = database;
        this.lookReader = lookReader;
        this.formations = formations;
        paths = new SpawnPaths(database, attachments.ToList());
        itemNames = new HeldItemNames(parameters);
        this.equipment = equipment.FirstOrDefault();
    }

    public const string KindName = "spawn";

    public string Kind => KindName;
    public string Description => "Creatures and gameobjects without a spawn in the database, and spawns of creatures at a wrong position (summons and wandering duplicates are told apart)";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        SpawnPools? creaturePools = null, gameObjectPools = null;
        var places = SeenPlaces.Find(context, token);
        var spots = await SharedSpots.Find(context, database, places);
        var known = new KnownElsewhere(context.Creatures, context.CreatureSpawns, spots, paths, await context.FormationsOf(formations), scripts);
        var misplaced = new MisplacedSpawns(context.Creatures, context.CreatureSpawns, places);
        var knowledge = new Knowledge(new SpawnDoubts(context, database, known, invisibility, summons == null ? ScriptedSummons.None : await summons.Load()), new WrongPhases(context.SpawnsOf), new SpawnPhases(context, phaseStore), await context.SpawnEventsOf(database),
            new NewSpawnLooks(lookReader, database, context), new UsualRespawns(database), misplaced, new NewSpawnPaths(context, pathWriter), spots);
        await itemNames.LoadItemsOf(database);
        var linkedTraps = new LinkedTraps(database.GetCachedGameObjectTemplates() ?? []);
        var sources = new SourcePoints(places);
        var noNewSpawns = new NoNewSpawns(Kind);
        uint previewIndex = 0;
        foreach (var place in places)
        {
            token.ThrowIfCancellationRequested();
            if (place.Units[0].IsGameObject && linkedTraps.Contains(database.GetCachedGameObjectTemplate(place.Units[0].Entry)))
                continue;
            if (sources.Of(place) is { } source)
            {
                if (source.Places[0] == place)
                    result.Add(Tell(source));
                continue;
            }
            var pools = place.Units[0].IsGameObject
                ? gameObjectPools ??= await SpawnPools.Load(database, true)
                : creaturePools ??= await SpawnPools.Load(database, false);
            if (FindSpot(place, pools, knowledge) is { } spot && sharedSpots.HasTableFor(spot))
            {
                // one row for all which appear there
                if (spot.Places[0] == place)
                    result.Add(await sharedSpots.Suggest(spot, spots));
                continue;
            }
            // each has its own index: the previews of several can be run together
            var (suggestion, noNewSpawn) = await Suggest(context, place, knowledge, pools, previewIndex++);
            if (noNewSpawn is { } why)
                noNewSpawns.Add(suggestion, place, why);
            else
                result.Add(suggestion);
        }
        result.AddRange(noNewSpawns.Suggest());
        result.AddRange(await unseen.Suggest(context, previewIndex));
    }

    /// <summary>What is known about all spawns.</summary>
    /// <param name="Doubts">whether something is a spawn at all</param>
    /// <param name="WrongPhases">spawns which only have a wrong phase</param>
    /// <param name="Phases">in which phases it can be</param>
    /// <param name="Events">which of the spawns in the database are only there in an event</param>
    /// <param name="Looks">for the addon rows</param>
    /// <param name="Respawns">the usual times</param>
    /// <param name="Misplaced">spawns which only have a wrong position</param>
    /// <param name="Paths">the paths which are added with the spawns</param>
    /// <param name="Spots">where the database has another creature</param>
    private sealed record Knowledge(SpawnDoubts Doubts, WrongPhases WrongPhases, SpawnPhases Phases, SpawnEvents Events, NewSpawnLooks Looks, UsualRespawns Respawns, MisplacedSpawns Misplaced, NewSpawnPaths Paths, SharedSpots Spots);

    private async Task<(SniffCandidate Suggestion, NoNewSpawn? Why)> Suggest(SniffExtractionContext context, SeenPlace place, Knowledge knowledge, SpawnPools pools, uint previewIndex)
    {
        var (doubts, wrongPhases, _, events, looks, usualRespawns, misplaced, newPaths, spots) = knowledge;
        var item = place.Units[0];
        var area = item.IsGameObject ? null : WanderArea.Of(place.Units);
        var position = area?.Home ?? place.Position;
        if (phaseWriter != null && !context.HasPhaseMasks && wrongPhases.Find(place) is { } inOtherPhase)
            return (await SuggestPhase(context, place, inOtherPhase, knowledge), null);
        var pool = FindPool(context, item, place.Position, pools);
        // (one pool for all of them: when it is there the others join it)
        var shared = FindSpot(place, pools, knowledge);
        var spot = shared?.Places[0] == place && pools.Of(shared.Spawn.Guid) == null ? shared : null;
        if (spot != null)
            pool = SpawnPoolPlan.ForSpotOf([spot.Spawn.Place, .. spot.AlsoThere.Select(s => s.Place).Where(s => pools.Of(s.Guid) == null)], sharedSpots.NamesOf(spot));
        var walkedBefore = newPaths.SameWalker(place);
        var path = newPaths.Of(place, area);
        var walks = path != null;
        var companion = item.IsGameObject ? null : context.WalkCompanions.Of(item.GuidString);
        var verdict = await doubts.Judge(place, area, pool, path?.Path);
        JudgeSpot(place, spot, knowledge, pools, shared, verdict);
        if (walkedBefore != null)
            verdict.IsKnown($"It walks the path of the one of the suggestion at {walkedBefore.Position.X:0} {walkedBefore.Position.Y:0}, and the two were never seen at once: probably it is the same one");
        if (pool == null && !item.IsGameObject && !verdict.IsDoubtful && misplaced.Find(place) is { } moved && events.UsualOf(false, [moved.Spawn.Guid]).Count == 0)
            return (SuggestMove(place, moved), null);
        var notes = verdict.Notes;
        if (item.Sightings.Any(s => s.Info.Spawned))
            notes.Add("It was also seen appearing (a respawn, or a script spawns it)");

        if (path != null)
        {
            verdict.AtMost(path.Path.Confidence);
            if (companion?.IsFollower == true)
                path = null;
            else
                notes.AddRange(newPaths.NotesOf(path, item.Entry));
        }
        if (companion is { } together)
            notes.Add(together.Describe(walks));

        // (what a spawn would get tells nothing when none is written)
        var notesOfRow = verdict.IsOnlyTold ? [] : notes;
        var (siblings, phases) = FindPhases(context, place, knowledge, await FindSiblings(context, place, usualRespawns, notesOfRow), spot, notesOfRow);
        // (one of a pool or on a spot with others would need them in each phase, too)
        var allPhases = !context.HasPhaseMasks && pool == null && spot == null ? knowledge.Phases.AllOf(item) : null;
        if (allPhases != null)
        {
            phases = allPhases;
            notesOfRow.Add($"It stayed in sight while the player went through the phases {string.Join(", ", phases)}, and went away with the last one: it gets a spawn in each of them");
        }
        else if (phases.Count > 1)
            verdict.AtMost(ExtractionConfidence.Medium);
        doubts.JudgeSpot(place, verdict);

        var row = await FindRow(context, place, area, walks, siblings, notesOfRow);
        if (pool is { } found)
            notes.Add(found.Note);
        if (!verdict.IsOnlyTold && shared is null or { IsReplaced: false } && sharedSpots.NoteOfPartners(spots, item.IsGameObject, spot?.Entries ?? [item.Entry]) is { } partners)
            notes.Add(partners);
        var ofEvents = events.UsualOf(item.IsGameObject, context.SpawnsOf(item).Select(s => s.Guid));
        if (ofEvents.Count > 0)
            notes.Add(events.Describe(ofEvents));
        var look = item.IsGameObject ? null : await looks.Of(place.Units, path != null);
        if (look != null && !verdict.IsOnlyTold)
            notes.Add(looks.NoteOf(look));
        if (look != null && !verdict.IsOnlyTold && await invisibility.DoubtOf(context.Sniffs, place.Units, CreatureAddonExtensions.AuraSpells(look.Difference.Auras)) is { } doubt)
            verdict.AtMost(ExtractionConfidence.Medium, doubt);
        var added = new NewSpawn(item, position, phases, row, pool, ofEvents, look == null ? null : guid => looks.UpdateOf(look, guid, $"{item.Name} ({item.Entry})"),
            path == null ? null : (spawn, hasAddon) => newPaths.Write(path, spawn, item.Name, hasAddon)) { IsInAllPhases = allPhases != null };
        var suggestion = new SniffCandidate
        {
            Id = $"spawn:{item.GuidString}", Kind = Kind, Entry = item.Entry, IsGameObject = item.IsGameObject, SniffGuids = new List<string> { item.GuidString },
            Packets = new List<int> { item.First.FirstPacket }, Notes = notes, Confidence = verdict.Confidence,
            Title = spot != null ? sharedSpots.TitleOf(spot, [item]) : $"{(item.IsGameObject ? "Gameobject" : "Creature")} {item.Name} ({item.Entry}) {(verdict.IsOnlyTold ? "has no spawn here, but probably needs none" : "is not in the database")} ({position.X:0} {position.Y:0} {position.Z:0}, map {item.Map})",
            Details = new { map = item.Map, x = position.X, y = position.Y, z = position.Z, o = item.First.FirstOrientation, phases, wanderDistance = item.IsGameObject ? null : (float?)row.WanderDistance },
            CreateQuery = verdict.IsOnlyTold ? null : execute => writer.Write(added, execute ? null : previewIndex),
            Preview = SniffPreview.Spawn.Of(item, position, phases)
        };
        return (suggestion, verdict.NoNewSpawn);
    }

    /// <summary>Whether another entry is at the same place.</summary>
    /// <param name="place">of the new one</param>
    /// <param name="spot">gets the new one, null = none does</param>
    /// <param name="knowledge">of all spawns</param>
    /// <param name="pools">of the database</param>
    /// <param name="shared">the spot of the place, also when another place of it comes first</param>
    /// <param name="verdict">gets what speaks against it</param>
    private void JudgeSpot(SeenPlace place, SharedSpot? spot, Knowledge knowledge, SpawnPools pools, SharedSpot? shared, SuggestionVerdict verdict)
    {
        if (spot is { IsNoChoice: true })
            verdict.IsKnown(spot.Note);
        else if (spot != null)
            verdict.AtMost(spot.Confidence, spot.Note);
        else if (shared != null)
            verdict.AtMost(ExtractionConfidence.Low, sharedSpots.WhatIsFirst(shared, place.Units[0], pools.Of(shared.Spawn.Guid)));
        else if (knowledge.Spots.InTurnWith(place) is { } earlier)
            verdict.AtMost(ExtractionConfidence.Low, SharedSpotSuggestions.WhatIsFirst(earlier));
    }

    /// <summary>What the other spawns of the entry have.</summary>
    private static async Task<SiblingSpawns> FindSiblings(SniffExtractionContext context, SeenPlace place, UsualRespawns usualRespawns, List<string> notes)
    {
        var item = place.Units[0];
        var siblings = item.IsGameObject
            ? SiblingSpawns.Of(context.GameObjectSpawns.Of(item.Entry), item.Map)
                .WithRespawnAround(context.GameObjectSpawns.Of(item.Entry).Where(s => s.Map == item.Map).Select(s => (s.Respawn, new Vector3(s.X, s.Y, s.Z))), place.Position)
            : SiblingSpawns.Of(context.CreatureSpawns[item.Entry], item.Map)
                .WithRespawnAround(context.CreatureSpawns[item.Entry].Where(s => s.Map == item.Map).Select(s => (s.Respawn, new Vector3(s.X, s.Y, s.Z))), place.Position);
        if (context.Respawns.Of(item.IsGameObject, item.Entry, item.Map) is { } seen && !(siblings.Respawn?.Min <= seen.Time.Min))
        {
            siblings = siblings with { Respawn = seen.Time };
            notes.Add($"It gets the respawn time of the sniff ({seen.Time}, seen {seen.Fitting.Times()})");
        }
        if (siblings.Respawn == null && !item.IsGameObject && await usualRespawns.Of(item.Entry, item.Map) is { } usualRespawn)
        {
            siblings = siblings with { Respawn = usualRespawn };
            notes.Add($"The entry has no other spawn: it gets the respawn time which creatures of its rank usually have on the map ({usualRespawn}), check it");
        }
        if (siblings is { SpawnMask: null, Difficulties: null } && context.DifficultiesOf(item) is { } difficulties)
        {
            siblings = siblings with { SpawnMask = difficulties.Mask, Difficulties = difficulties.List };
            notes.Add(difficulties.Note);
        }
        return siblings;
    }

    private static (SiblingSpawns Siblings, List<uint> Phases) FindPhases(SniffExtractionContext context, SeenPlace place, Knowledge knowledge, SiblingSpawns siblings, SharedSpot? spot, List<string> notes)
    {
        var (item, seenPhases) = (place.Units[0], knowledge.Phases);
        if (siblings.PhaseMask == null && context.HasPhaseMasks && seenPhases.UsualMaskAround(item, place.Position) is { } maskAround and not SiblingSpawns.NormalPhaseMask)
        {
            siblings = siblings with { PhaseMask = maskAround };
            notes.Add($"The spawns of the entry don't tell its phase: it gets the mask {maskAround} like most seen spawns around it");
            return (siblings, []);
        }
        if (spot != null)
        {
            // both have to be there for the same players
            return (siblings with { PhaseMask = spot.Spawn.PhaseMask ?? siblings.PhaseMask }, [.. (spot.Spawn.PhaseId ?? []).Where(p => p > 0).Select(p => (uint)p)]);
        }
        return (siblings, ChoosePhases(context, place, seenPhases, siblings, notes));
    }

    private SniffCandidate Tell(SourcePoint source)
    {
        var (item, position) = (source.Places[0].Units[0], source.Places[0].Position);
        var units = source.Places.SelectMany(p => p.Units).ToList();
        return new SniffCandidate
        {
            Id = $"spawn:{item.GuidString}", Kind = Kind, Entry = item.Entry, Confidence = ExtractionConfidence.Low, Notes = [source.Note],
            SniffGuids = [.. units.Select(u => u.GuidString).Take(SniffCandidate.MaxGuids)], Packets = [.. units.Select(u => u.First.FirstPacket).Distinct().Order().Take(SniffCandidate.MaxPackets)],
            Title = $"{item.Name} ({item.Entry}) appears again and again at one point ({position.X:0} {position.Y:0} {position.Z:0}, map {item.Map}), {source.Seen} seen",
            Details = new { map = item.Map, x = position.X, y = position.Y, z = position.Z, o = item.First.FirstOrientation, seen = source.Seen }
        };
    }

    /// <summary>The spawn is there, only somewhere else.</summary>
    private SniffCandidate SuggestMove(SeenPlace place, MisplacedSpawn moved)
    {
        var (item, position) = (place.Units[0], place.Position);
        var spawn = moved.Spawn;
        return new SniffCandidate
        {
            Id = $"spawn:{item.GuidString}", Kind = Kind, Entry = item.Entry, IsGameObject = item.IsGameObject, DatabaseGuid = spawn.Guid, SniffGuids = [item.GuidString], Packets = [item.First.FirstPacket],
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

    /// <summary>The spawn is there, only in another phase.</summary>
    private async Task<SniffCandidate> SuggestPhase(SniffExtractionContext context, SeenPlace place, PlacedSpawn spawn, Knowledge knowledge)
    {
        var (item, position) = (place.Units[0], place.Position);
        var notes = new List<string>();
        var (_, phases) = FindPhases(context, place, knowledge, await FindSiblings(context, place, knowledge.Respawns, []), null, notes);
        var old = string.Join(", ", spawn.Phases ?? []);
        var isKnown = phases is [var phase] && WrongPhases.CanMoveTo(phase, item, spawn);
        notes.Insert(0, $"The spawn {spawn.Guid} of the entry is on the very spot, in the phase {old}, and the player did not have that one when this was seen: a new spawn would double it" +
                        (isKnown ? "" : ". In which phase it belongs is not sure: nothing is written"));
        notes.Add($"When it is in the phase {old} as well, add a second spawn instead");
        return new SniffCandidate
        {
            Id = $"spawn:{item.GuidString}", Kind = Kind, Entry = item.Entry, IsGameObject = item.IsGameObject, DatabaseGuid = spawn.Guid, SniffGuids = [item.GuidString], Packets = [item.First.FirstPacket],
            Confidence = isKnown ? ExtractionConfidence.Medium : ExtractionConfidence.Low, Notes = notes,
            Title = $"{item.Name} ({item.Entry}) is in {(isKnown ? $"phase {phases[0]}" : "another phase")}, and its spawn in {old} ({position.X:0} {position.Y:0} {position.Z:0}, map {item.Map})",
            Details = new { map = item.Map, x = position.X, y = position.Y, z = position.Z, phases, inDatabase = spawn.Phases },
            CreateQuery = isKnown ? _ => Task.FromResult(phaseWriter!.SetPhase(item.IsGameObject, spawn.Guid, phases[0], item.Name)) : null
        };
    }

    /// <summary>The spot of the place, when nothing in the database chooses what is there already.</summary>
    private static SharedSpot? FindSpot(SeenPlace place, SpawnPools pools, Knowledge knowledge) =>
        knowledge.Spots.Of(place) is { } spot && pools.At(place.Units[0].Map, place.Position) == null && knowledge.Events.UsualOf(spot.IsGameObject, [spot.Spawn.Guid]).Count == 0 ? spot : null;

    /// <summary>What chooses if the spawn is there. null = it always is.</summary>
    private static SpawnPoolPlan? FindPool(SniffExtractionContext context, SniffedObject item, Vector3 position, SpawnPools pools)
    {
        var all = item.IsGameObject ? context.GameObjects : context.Creatures;
        return SpawnPoolPlan.Find(pools, context.SpawnsOf(item), item.Map, position,
            guid => all.Any(o => o.DatabaseGuid == guid && SniffExtractionContext.Overlap(o, item)));
    }

    private async Task<SpawnRow> FindRow(SniffExtractionContext context, SeenPlace place, WanderArea? area, bool hasPath, SiblingSpawns siblings, List<string> notes)
    {
        if (siblings.Respawn == null)
            notes.Add(UnknownRespawn);
        var item = place.Units[0];
        return item.IsGameObject
            ? new SpawnRow(siblings, 0, 0)
            : new SpawnRow(siblings, hasPath ? 0 : FindWanderDistance(context, place, area, siblings, notes), await FindEquipment(item, siblings, notes));
    }

    /// <summary>The phases the spawn can be of, as far as they can be told apart.</summary>
    private static List<uint> ChoosePhases(SniffExtractionContext context, SeenPlace place, SpawnPhases seenPhases, SiblingSpawns siblings, List<string> notes)
    {
        var item = place.Units[0];
        // the player has the phase everywhere: only what comes and goes with one is of it
        var cameWithPhase = SpawnPhases.FoundFor(item) != null;
        if (!cameWithPhase && !context.HasPhaseMasks)
        {
            if (SiblingSpawns.PhaseOfNearest(context.SpawnsOf(item).Where(s => item.CanBeIn(s.Phases)), item.Map, place.Position) is { } nearest)
            {
                if (nearest != 0 && nearest != siblings.PhaseId)
                    notes.Add($"It gets the phase {nearest} like the closest spawns of the entry");
                return nearest != 0 ? [nearest] : [];
            }
            if (siblings.PhaseId is { } same && item.CanBeIn(same))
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
            return context.HasPhaseMasks ? [] : seenPhases.ForEverybody(item.Map);
        if (!context.HasPhaseMasks && (!cameWithPhase || seenPhases.UsualAround(item, place.Position) == 0) && !phases.Exists(p => seenPhases.IsUsed(p, item.Map)))
        {
            notes.Add($"The player was in phase {phases.First(ShownItems.InNote)}, which the database does not have on this map. {(cameWithPhase ? "The seen spawns around it have none" : "It did not come or go with it")}, so it gets none");
            return seenPhases.ForEverybody(item.Map);
        }
        var seen = cameWithPhase
            ? $"It appeared or disappeared together with phase {phases.First(ShownItems.InNote)}"
            : $"The player was in phase {phases.First(ShownItems.InNote)}";
        if (context.HasPhaseMasks)
        {
            // most of a zone is in the phase which the player has there: that alone tells nothing
            if (!cameWithPhase && siblings.PhaseMask == SiblingSpawns.NormalPhaseMask)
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

    /// <summary>Who wanders does not stay on one place for so long.</summary>
    private const int StandsSeconds = 60;

    /// <summary>It only looks dead. (the aura can come in a packet of its own)</summary>
    private static bool IsCorpse(SniffExtractionContext context, SniffedObject unit) => unit.Sightings.Exists(s => context.Sniffs[s.Sniff].EventsByGuid[unit.GuidString]
        .Any(e => e is { Type: SniffEventType.AuraApplied, Spell: { } aura } && context.Spells.IsEndlessFeignDeath(aura)));

    /// <summary>0 = it stands.</summary>
    private static float FindWanderDistance(SniffExtractionContext context, SeenPlace place, WanderArea? area, SiblingSpawns siblings, List<string> notes)
    {
        var others = context.WanderDistances;
        if (area is { } seen)
            return others.Settle(place.Units[0], seen.Distance, place.Units.Sum(u => u.Moves), notes);
        var moves = place.Units.Sum(u => u.Moves);
        // e.g. ready to fight, at work, or sitting: one which wanders does not stand like that
        if (moves == 0 && place.Units.Exists(u => u.First.State is { } state && (state.Emotes.Usual > 0 || state.StandStates.Usual > 0)))
            return 0;
        if (moves == 0 && ShortStops.SecondsInSight(context.Sniffs, place) >= StandsSeconds)
            return 0;
        if (moves == 0 && place.Units.Exists(u => IsCorpse(context, u)))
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
        return siblings.EquipmentId is > 0 and var usual ? usual : sets.Count > 0 ? (int)sets[0].Id : 0;
    }


}
