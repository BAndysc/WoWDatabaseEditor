using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Common.Utils;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.GameEvents;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Phases;
using WDE.PacketViewer.Extraction.Pools;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction;

/// <param name="Sniff">its index</param>
/// <param name="Info">what the sniff tells about the object</param>
public readonly record struct Sighting(int Sniff, SniffObjectInfo Info);

/// <summary>Seen in a sniff, but the database has no template for it.</summary>
public readonly record struct UnknownEntry(bool IsGameObject, uint Entry);

/// <summary>A creature or a gameobject of the sniffs. One server object seen in several sniffs is one item.</summary>
public sealed class SniffedObject
{
    public required UniversalGuid Guid { get; init; }
    public required string GuidString { get; init; }
    /// <summary>The copy of the world where it was seen, null = the client is older than that.</summary>
    public Shard? Shard => Utils.Shard.Of(Guid);
    public uint Entry => Guid.Entry;
    public bool IsGameObject => Guid.Type == UniversalHighGuid.GameObject;
    public required int Map { get; init; }
    public string? Name { get; init; }
    /// <summary>The object in each sniff it was seen in: the index of the sniff and what is known about it there.</summary>
    public List<Sighting> Sightings { get; } = new();
    public List<MovementTrack> Tracks { get; } = new();
    /// <summary>It appeared somewhere above or beside its place and jumped there at once.</summary>
    public bool JumpsAtSpawn { get; set; }
    public int Moves { get; set; }
    /// <summary>The ones which are for a fight: to somebody, and the way back.</summary>
    public int FightMoves { get; set; }
    public int OwnMoves => Moves - FightMoves;
    /// <summary>The server sent it on a round without an end, and it flies.</summary>
    public bool CirclesInTheAir => Tracks.Exists(t => t is { IsCyclic: true, Flies: true });
    /// <summary>1 = moves randomly for sure, 0 = follows a path.</summary>
    public float RandomRatio { get; set; }

    /// <summary>All phases which the player had while it was in sight, null = not known.</summary>
    public HashSet<uint>? PhasesOfPlayer { get; private set; }

    /// <summary>The player who saw it can see a spawn of these phases.</summary>
    /// <param name="phases">of the spawn, null = the core has masks</param>
    public bool CanBeIn(SmallReadOnlyList<int>? phases) => PlayerPhases.CanSee(PhasesOfPlayer, phases);

    /// <param name="phase">of a spawn, 0 = none</param>
    public bool CanBeIn(uint phase) => phase is 0 or PlayerPhases.Default || PhasesOfPlayer?.Contains(phase) != false;

    /// <param name="sighting">one more</param>
    /// <param name="phases">of the player in that sniff</param>
    internal void Add(Sighting sighting, PlayerPhases phases)
    {
        // (not known in one of the sniffs = not known)
        var had = phases.During(sighting.Info);
        if (Sightings.Count == 0)
            PhasesOfPlayer = had;
        else if (had == null)
            PhasesOfPlayer = null;
        else
            PhasesOfPlayer?.UnionWith(had);
        Sightings.Add(sighting);
    }

    public ICreature? DatabaseCreature { get; set; }
    public IGameObject? DatabaseGameObject { get; set; }
    public uint? DatabaseGuid => DatabaseCreature?.Guid ?? DatabaseGameObject?.Guid;

    /// <summary>It has none which the player could see, but one of the entry stands on the very spot: that is it, only its phase is another one.</summary>
    public uint? SpawnOfOtherPhase { get; set; }

    /// <summary>Other database spawns of the entry at the same place, e.g. in another phase.</summary>
    public List<uint> AlternativeSpawns { get; } = new();

    public SniffObjectInfo First => Sightings[0].Info;
    /// <summary>Set by a unit or a spell, or only ever seen appearing: not a spawn of the database.</summary>
    public bool IsSummon => Sightings.Any(s => s.Info.SummonedBy != null || s.Info.CreatedBySpell != null);
    public bool IsPassenger => Sightings.Any(s => s.Info.IsPassenger);
    public bool WasAlreadyThere => Sightings.Any(s => s.Info.TimesInRange > 0);
    public Vector3? Position => First.HomePosition is { } p ? new Vector3(p[0], p[1], p[2]) : null;
    public float Facing => First.HomeOrientation ?? (IsGameObject && First.Rotation is { } r ? 2 * MathF.Atan2(r[2], r[3]) : 0);
}

/// <summary>The sniffs joined with the world database: which sniffed object is which spawn.</summary>
public sealed class SniffExtractionContext
{
    /// <summary>A sniffed object this close to a spawn of its entry is that spawn.</summary>
    public const float MatchDistance = 5;
    /// <summary>Spawns of the database are often some yards beside the place where the creature appears, but not farther.</summary>
    private const float FarFromHome = 20;

    public required IReadOnlyList<SniffEventCollector> Sniffs { get; init; }
    public required List<SniffedObject> Creatures { get; init; }
    public required List<SniffedObject> GameObjects { get; init; }
    /// <summary>Which the core does not have: what was seen there is left out.</summary>
    public IReadOnlySet<int>? MissingMaps { get; init; }
    /// <summary>Entries the database has no template for, e.g. of a newer expansion. Their objects are left out.</summary>
    public required IReadOnlyCollection<UnknownEntry> UnknownEntries { get; init; }
    public required IReadOnlyDictionary<uint, IReadOnlyList<ICreature>> CreatureSpawns { get; init; }
    public required CreatureAddons Addons { get; init; }
    public required GameObjectSpawns GameObjectSpawns { get; init; }
    /// <summary>Scripts which make creatures act though they have no script of their own.</summary>
    public required CreatureScriptUses OtherScripts { get; init; }
    public required IDbcSpellService Spells { get; init; }
    /// <summary>0 = not known.</summary>
    public required uint CoreMajorVersion { get; init; }
    /// <summary>Also report what the database has already, to compare.</summary>
    public bool IncludeExisting { get; init; }
    public uint? OnlyEntry { get; init; }

    private readonly Lock combatLock = new();
    private IReadOnlyList<CombatRecord>? combatRecords;

    /// <summary>All creatures which fought, spoke or died: several extractors need them, the first one lets the observer read the sniffs.</summary>
    public IReadOnlyList<CombatRecord> CombatRecordsOf(CombatObserver observer, CancellationToken token)
    {
        lock (combatLock)
            return combatRecords ??= observer.Observe(Sniffs, OnlyEntry, token);
    }

    /// <summary>The core has `phaseMask`, the phase ids of newer clients say nothing there.</summary>
    public bool HasPhaseMasks => hasPhaseMasks ??= CreatureSpawns.Values.Any(spawns => spawns.Any(s => s.PhaseMask != null));
    private bool? hasPhaseMasks;

    /// <summary>The ones of its entry in the database.</summary>
    public IEnumerable<PlacedSpawn> SpawnsOf(SniffedObject item) => item.IsGameObject
        ? GameObjectSpawns.Of(item.Entry).Select(s => new PlacedSpawn(s.Guid, s.Map, new Vector3(s.X, s.Y, s.Z)) { Phases = s.PhaseId })
        : CreatureSpawns[item.Entry].Select(s => new PlacedSpawn(s.Guid, s.Map, new Vector3(s.X, s.Y, s.Z)) { Phases = s.PhaseId });

    /// <summary>One of the sniffs is of a newer client than the core.</summary>
    public bool HasNewerClient => Sniffs.Any(s => new SniffAge(s.ClientMajorVersion, CoreMajorVersion).IsNewer);

    /// <summary>The age of the sniff with the object.</summary>
    public SniffAge AgeOf(SniffedObject item) => new(Sniffs[item.Sightings[0].Sniff].ClientMajorVersion, CoreMajorVersion);

    private PlayerSummons? playerSummons;
    public PlayerSummons PlayerSummons => playerSummons ??= new PlayerSummons(Sniffs, Spells);

    /// <summary>A class brings it along, and nobody asked for just this one.</summary>
    public bool HasNothingToScript(uint entry) => OnlyEntry == null && PlayerSummons.Of(entry) is { Kind: PlayerSummonKind.OfClass };

    /// <summary>The spawns which walk together in the sniffs.</summary>
    public IReadOnlyList<SeenFormation> SeenFormations => field ??= SeenFormation.Find(this);
    /// <summary>The ones without a spawn which walk together with another creature.</summary>
    public WalkCompanions WalkCompanions => field ??= WalkCompanions.Find(this);

    /// <summary>Creatures which went a long way because the player took their quest or selected their gossip: they do that with other players, too.</summary>
    public IReadOnlySet<uint> EscortedEntries => field ??= Sniffs.SelectMany(s => SceneEscort.Of(s.Events)).Select(e => e.Entry).ToHashSet();

    /// <summary>The creatures of these entries appear somewhere else and come to their places from there.</summary>
    internal Arrivals Arrivals => field ??= new Arrivals(Creatures);

    private readonly Dictionary<uint, IReadOnlyList<StopHabit>> stopHabits = new();

    /// <summary>What the creatures of the entry do at the stops of all their paths.</summary>
    internal IReadOnlyList<StopHabit> StopHabitsOf(uint entry)
    {
        lock (stopHabits)
            return stopHabits.TryGetValue(entry, out var known) ? known : stopHabits[entry] = StopHabits.Find(Creatures.Where(c => c.Entry == entry && c.Tracks.Count > 0)
                .SelectMany(c => c.Sightings, (c, sighting) => Sniffs[sighting.Sniff].EventsByGuid[c.GuidString]));
    }

    private IReadOnlySet<uint> SentAwayEntries => field ??= SentAway.FindEntries(Sniffs, Creatures);

    /// <summary>A script sends the creatures of the entry from one thing to another: they neither wander nor have paths.</summary>
    public bool GoesToThings(uint entry) => Sniffs.Any(s => s.Visits.Of(entry)?.AreItsWay == true);

    /// <summary>The player makes creatures of the entry go somewhere: their way is a part of a quest.</summary>
    public bool WalksForPlayer(uint entry) => EscortedEntries.Contains(entry) || SentAwayEntries.Contains(entry);

    public required SeenWanderDistances WanderDistances { get; init; }

    /// <summary>All auras which creatures had when they came into sight.</summary>
    public IReadOnlySet<uint> SeenAuras => field ??= Creatures.SelectMany(c => c.Sightings).Select(s => s.Info.State).OfType<SniffCreatureState>().SelectMany(s => s.Auras).ToHashSet();

    private OccupiedSpots CreaturesOnSpots => field ??= new OccupiedSpots(Creatures, HomesOf);
    private OccupiedSpots ObjectsOnSpots => field ??= new OccupiedSpots(GameObjects, HomesOf);
    private IEnumerable<Vector3> HomesOf(SniffedObject item) => SpawnsOf(item).Where(spawn => spawn.Map == item.Map).Select(spawn => spawn.Position);

    /// <summary>The spawn at the spot can't be the one of the object: another entry stood exactly there at the same time.</summary>
    public bool IsSpotTakenFrom(SniffedObject item, Vector3 spot) => (item.IsGameObject ? ObjectsOnSpots : CreaturesOnSpots).IsTakenFrom(item, spot);

    /// <summary>What the spawns of each seen dungeon have, also those of entries which were not seen.</summary>
    internal ILookup<int, MapDifficulties.OfSpawn> DifficultiesOfSpawns { private get; init; } = Enumerable.Empty<MapDifficulties.OfSpawn>().ToLookup(_ => 0);

    private static async Task<ILookup<int, MapDifficulties.OfSpawn>> LoadDifficulties(IReadOnlyList<SniffEventCollector> sniffs, IEnumerable<SniffedObject> missing, IDatabaseProvider database)
    {
        var result = new List<(int Map, MapDifficulties.OfSpawn Spawn)>();
        foreach (var map in missing.Where(o => sniffs[o.Sightings[0].Sniff].IsDungeon(o.Map)).Select(o => o.Map).Distinct())
            result.AddRange((await database.GetCreaturesByMapAsync(map)).Select(s => (map, new MapDifficulties.OfSpawn(s.SpawnMask, s.Difficulties))));
        return result.ToLookup(s => s.Map, s => s.Spawn);
    }

    /// <returns>null = it is in no dungeon, or the client was not told the difficulty</returns>
    internal MapDifficulties? DifficultiesOf(SniffedObject item) =>
        Sniffs[item.Sightings[0].Sniff] is var sniff && sniff.IsDungeon(item.Map) && sniff.DifficultyAt(item.First.FirstPacket) is { } seen
            ? MapDifficulties.Of(seen, sniff.IsRaid(item.Map), DifficultiesOfSpawns[item.Map]) : null;

    /// <summary>In yards: farther away nobody sees what the other one does.</summary>
    private const float TogetherYards = 40;
    private Dictionary<string, Vector3> PlacesByGuid => field ??= Creatures.Where(c => c.Position != null).DistinctBy(c => c.GuidString).ToDictionary(c => c.GuidString, c => c.Position!.Value);

    /// <summary>The two creatures can do something together, also when nobody knows where one of them lives.</summary>
    public bool AreNear(string guid, string other) => !PlacesByGuid.TryGetValue(guid, out var place) || !PlacesByGuid.TryGetValue(other, out var otherPlace) || Vector3.Distance(place, otherPlace) <= TogetherYards;

    /// <summary>What creatures say after the hits of a spell.</summary>
    internal HitLineFinder HitLines => field ??= new HitLineFinder(Sniffs);
    /// <summary>Who waits for the death of somebody.</summary>
    internal DeathAnswerFinder DeathAnswers => field ??= new DeathAnswerFinder(Sniffs);
    private readonly Dictionary<uint, SilentRoutine?> routines = [];
    /// <summary>What the creatures of an entry do again and again in the same order. null = nothing like that</summary>
    internal SilentRoutine? RoutineOf(uint entry)
    {
        if (!routines.TryGetValue(entry, out var routine))
            routine = routines[entry] = SilentRoutine.Find([.. Creatures.Where(c => c.Entry == entry && !c.IsPassenger)
                .SelectMany(c => c.Sightings.Select(s => (s.Sniff, s.Info.Guid, HasPath: c.DatabaseCreature?.MovementType.HasPath() == true))).DistinctBy(s => (s.Sniff, s.Guid)).Select(s =>
                {
                    IReadOnlyList<SniffEvent> events = [.. Sniffs[s.Sniff].EventsByGuid[s.Guid]];
                    return new DeedsOfUnit(s.Sniff, s.Guid, events) { Trips = s.HasPath ? null : HomeTrips.Of(events) };
                })]);
        return routine;
    }
    internal HitScenes HitScenes => field ??= new HitScenes(Sniffs, HitLines);

    /// <summary>The emotes and lines of creatures in each sniff, in the order of time: few events, for what looks at them again for each entry.</summary>
    internal IReadOnlyList<IReadOnlyList<SniffEvent>> EmotesAndLines => field ??= [.. Sniffs.Select(s => (IReadOnlyList<SniffEvent>)[.. s.Events.Where(e => e is { Type: SniffEventType.Emote or SniffEventType.Chat, IsOfCreature: true })])];

    /// <summary>What the creatures cast in each sniff, in the order of time.</summary>
    internal IReadOnlyList<IReadOnlyList<SniffEvent>> Casts => field ??= [.. Sniffs.Select(s => (IReadOnlyList<SniffEvent>)[.. s.Events.Where(e => e is { Type: SniffEventType.SpellCast, IsOfCreature: true })])];

    public SeenHits Hits => field ??= new SeenHits(Sniffs.Select(s => s.Events));

    /// <summary>How soon things came back.</summary>
    public SeenRespawns Respawns => field ??= new SeenRespawns([.. Sniffs.Select(s => s.Events)], [.. Creatures, .. GameObjects]);
    /// <summary>Spawns which the database brings back too soon.</summary>
    public IReadOnlyList<LateRespawn> LateRespawns => field ??= Extraction.LateRespawns.Find([.. Sniffs.Select(s => s.Events)], [.. Creatures, .. GameObjects]);

    /// <summary>The auras of the players which change what they see or bring a companion, by the spell.</summary>
    public IReadOnlyDictionary<uint, SeenPlayerAura> PhasingAuras => field ??= FindPhasingAuras();

    private Dictionary<uint, SeenPlayerAura> FindPhasingAuras()
    {
        var auras = new Dictionary<uint, SeenPlayerAura>();
        foreach (var sniff in Sniffs)
            if (sniff.PlayerGuid is { } player)
                SeenPlayerAura.Read(sniff.Events, sniff.Areas, player.ToHexString(), spell => Spells.IsPhasing(spell) || Spells.BringsCompanion(spell), auras);
        return auras;
    }

    public SwitchedAuras SwitchedAuras => field ??= new SwitchedAuras(Sniffs.Select(s => s.Events));

    private Task<SpawnFormations>? formations;
    /// <summary>Read once for all extractors.</summary>
    public Task<SpawnFormations> FormationsOf(SpawnFormationsLoader loader) => formations ??= loader.Load();

    private Task<SpawnEvents>? spawnEvents;
    /// <summary>Read once for all extractors.</summary>
    public Task<SpawnEvents> SpawnEventsOf(IDatabaseProvider database) => spawnEvents ??= SpawnEvents.Load(database);

    /// <summary>The entries whose own script has nothing in it.</summary>
    public IReadOnlySet<uint> EntriesWithEmptyScript { get; init; } = new HashSet<uint>();

    /// <summary>The scripts which make the creature act, null = none.</summary>
    public string? ScriptsOf(ICreatureTemplate template)
    {
        var other = string.Join(", ", OtherScripts.Of(template.Entry));
        var own = EntriesWithEmptyScript.Contains(template.Entry) ? "" : string.Join(" ", new[] { template.AIName, template.ScriptName }.Where(n => !string.IsNullOrEmpty(n)));
        return own.Length + other.Length == 0 ? null : own.Length > 0 && other.Length > 0 ? $"{own}, {other}" : own + other;
    }

    public static async Task<SniffExtractionContext> Create(IReadOnlyList<SniffEventCollector> sniffs, ICachedDatabaseProvider database,
        IDbcSpellService spells, ISniffScriptUsageProvider? scriptUsage, uint? onlyEntry, bool includeExisting, CancellationToken token, uint coreMajorVersion = 0, IReadOnlySet<int>? missingMaps = null)
    {
        // right after the start the templates are still loading: every creature would look like it has none
        await database.WaitForCache();
        await RefreshTemplates(sniffs, database, token);

        var (objects, unknownEntries) = FindObjects(sniffs, database, onlyEntry, missingMaps);
        var creatures = objects.Where(o => !o.IsGameObject).ToList();
        var gameObjects = objects.Where(o => o.IsGameObject).ToList();
        var creatureSpawns = await LoadCreatureSpawns(database, creatures, token);
        var gameObjectSpawns = await Extraction.GameObjectSpawns.Load(database, gameObjects.Select(c => c.Entry).Distinct().ToList(), token);

        var wanderDistances = new SeenWanderDistances(creatures);
        Match(creatures, entry => creatureSpawns[entry], s => s.Guid, s => s.Map, s => new Vector3(s.X, s.Y, s.Z),
            s => s.PhaseId, (o, s) => o.DatabaseCreature = s, s => s.MovementType == MovementType.Random ? s.WanderDistance : 0, wanderDistances.CanBeAway);
        foreach (var creature in creatures)
            if (creature is { DatabaseCreature: null, IsSummon: false, Position: { } at })
                creature.SpawnOfOtherPhase = creatureSpawns[creature.Entry].FirstOrDefault(s => s.Map == creature.Map && !creature.CanBeIn(s.PhaseId) && Vector3.Distance(new Vector3(s.X, s.Y, s.Z), at) <= WrongPhases.SameSpot)?.Guid;
        Match(gameObjects, gameObjectSpawns.Of, s => s.Guid, s => s.Map, s => new Vector3(s.X, s.Y, s.Z),
            s => s.PhaseId, (o, s) => o.DatabaseGameObject = s, _ => 0, _ => 0);

        var emptyScripts = await EmptyScripts.Load(database);
        var withEmptyScript = new HashSet<uint>();
        foreach (var entry in creatureSpawns.Keys)
            if (database.GetCachedCreatureTemplate(entry) is { } template && await emptyScripts.Has(template))
                withEmptyScript.Add(entry);

        return new SniffExtractionContext
        {
            EntriesWithEmptyScript = withEmptyScript,
            DifficultiesOfSpawns = await LoadDifficulties(sniffs, objects.Where(o => o is { DatabaseCreature: null, DatabaseGameObject: null, IsSummon: false }), database),
            OtherScripts = scriptUsage == null ? CreatureScriptUses.None : await scriptUsage.FindScripts(creatureSpawns.Keys),
            Spells = spells, CoreMajorVersion = coreMajorVersion, Sniffs = sniffs, UnknownEntries = unknownEntries, Creatures = creatures, GameObjects = gameObjects, CreatureSpawns = creatureSpawns,
            Addons = new CreatureAddons(database, onlyEntry == null), GameObjectSpawns = gameObjectSpawns, WanderDistances = wanderDistances, IncludeExisting = includeExisting, OnlyEntry = onlyEntry, MissingMaps = missingMaps
        };
    }

    /// <summary>While the templates are loaded again after a change, this updates the cached ones the extractors look at.</summary>
    private static async Task RefreshTemplates(IReadOnlyList<SniffEventCollector> sniffs, ICachedDatabaseProvider database, CancellationToken token)
    {
        foreach (var (isGameObject, entry) in sniffs.SelectMany(s => s.Objects.Keys).Where(g => g.Entry != 0)
                     .Select(g => (g.Type == UniversalHighGuid.GameObject, g.Entry)).Distinct())
        {
            token.ThrowIfCancellationRequested();
            // (one which is not in the cache would be a query each time)
            if (isGameObject && database.GetCachedGameObjectTemplate(entry) != null)
                await database.GetGameObjectTemplate(entry);
            else if (!isGameObject && database.GetCachedCreatureTemplate(entry) != null)
                await database.GetCreatureTemplate(entry);
        }
    }

    /// <summary>The creatures and gameobjects of all sniffs, and the entries which the database does not have.</summary>
    private static (IReadOnlyCollection<SniffedObject> Objects, HashSet<UnknownEntry> UnknownEntries) FindObjects(
        IReadOnlyList<SniffEventCollector> sniffs, ICachedDatabaseProvider database, uint? onlyEntry, IReadOnlySet<int>? missingMaps)
    {
        var objects = new Dictionary<UniversalGuid, SniffedObject>();
        var unknownEntries = new HashSet<UnknownEntry>();
        for (int i = 0; i < sniffs.Count; ++i)
        {
            var phases = new PlayerPhases(sniffs[i].Events);
            foreach (var (guid, info) in sniffs[i].Objects)
            {
                if (guid.Type is not (UniversalHighGuid.Creature or UniversalHighGuid.Vehicle or UniversalHighGuid.GameObject) ||
                    guid.Entry == 0 || onlyEntry.HasValue && guid.Entry != onlyEntry || info.FirstPosition == null)
                    continue;
                var map = Extraction.MissingMaps.MapOf(guid, info);
                if (missingMaps?.Contains(map) == true)
                    continue;
                bool isGameObject = guid.Type == UniversalHighGuid.GameObject;
                var name = isGameObject ? database.GetCachedGameObjectTemplate(guid.Entry)?.Name : database.GetCachedCreatureTemplate(guid.Entry)?.Name;
                if (name == null)
                {
                    unknownEntries.Add(new UnknownEntry(isGameObject, guid.Entry));
                    continue;
                }
                if (!objects.TryGetValue(guid, out var item))
                    item = objects[guid] = new SniffedObject
                    {
                        Guid = guid, GuidString = info.Guid, Name = name,
                        Map = map
                    };
                item.Add(new Sighting(i, info), phases);
                AddMovement(item, sniffs[i], i);
            }
        }
        return (objects.Values, unknownEntries);
    }

    private static void AddMovement(SniffedObject item, SniffEventCollector sniff, int sniffIndex)
    {
        if (!sniff.Waypoints.State.TryGetValue(item.Guid, out var movement) || movement.Paths.Count == 0)
            return;
        foreach (var track in PatrolPathFinder.Split(movement))
        {
            track.Sniff = sniffIndex;
            if (track.StandsSince is { } since && StandingCreature.StoodFor(sniff.EventsByGuid[item.GuidString], sniff.TimeOf(since), track.Points[^1].Position) is > 0 and var stood)
                track.Points[^1] = track.Points[^1] with { AtLeastMs = stood };
            item.Tracks.Add(track);
        }
        item.JumpsAtSpawn |= movement.Paths[0] is { IsFirstPathAfterSpawn: true, Segments: [{ JumpGravity: not null }, ..] };
        // (nobody walks when it falls to its place)
        var moves = item.Sightings[^1].Info.LandedAt != null ? movement.Paths.Count - 1 : movement.Paths.Count;
        if (moves == 0)
            return;
        var ratio = Math.Clamp(sniff.RandomMovement.RandomMovementPacketRatio(item.Guid), 0, 1);
        // (the server told its whole way)
        item.RandomRatio = item.Tracks.Exists(t => t.IsCyclic) ? 0 : (item.RandomRatio * item.Moves + ratio * moves) / (item.Moves + moves);
        item.Moves += moves;
        item.FightMoves += movement.Paths.Count(p => p.IsFirstPathAfterCombat || p.Segments.Exists(s => s.FinalTarget != null));
    }

    private static async Task<Dictionary<uint, IReadOnlyList<ICreature>>> LoadCreatureSpawns(ICachedDatabaseProvider database, List<SniffedObject> creatures, CancellationToken token)
    {
        var spawns = new Dictionary<uint, IReadOnlyList<ICreature>>();
        var choices = (await database.GetCreatureSpawnChoicesAsync()).ToLookup(c => c.Entry);
        foreach (var entry in creatures.Select(c => c.Entry).Distinct())
        {
            token.ThrowIfCancellationRequested();
            spawns[entry] = SpawnChoiceExtensions.WithChoices(entry, await database.GetCreaturesByEntryAsync(entry), [.. choices[entry]]);
        }
        return spawns;
    }

    /// <summary>Several spawns can stand at the same place in different phases: a bit is added to the distance of the
    /// ones in another phase than the object was seen in.</summary>
    public static float PhasePenalty(List<uint>? seen, SmallReadOnlyList<int>? spawn)
    {
        if (seen == null || spawn is not { } phases)
            return 0;
        foreach (var phase in phases)
            if (seen.Contains((uint)phase))
                return 0;
        return 1;
    }

    /// <summary>Added to the distance of the pairs which are only possible because the unit wanders: the others choose first.</summary>
    private const float WandererPenalty = 1000;

    /// <summary>The closest pairs first. One spawn can be several sniffed objects only when they did not live at the same
    /// time (a respawn). "wander" is how far the spawn wanders in the database, "away" how far from its home the unit can be by
    /// what the sniffs show.</summary>
    private static void Match<T>(List<SniffedObject> objects, Func<uint, IReadOnlyList<T>> spawnsOf, Func<T, uint> guid,
        Func<T, int> map, Func<T, Vector3> position, Func<T, SmallReadOnlyList<int>?> phases, Action<SniffedObject, T> assign, Func<T, float> wander, Func<SniffedObject, float> away) where T : class
    {
        var pairs = new List<(float distance, SniffedObject item, T spawn)>();
        var occupied = new OccupiedSpots(objects, item => spawnsOf(item.Entry).Where(spawn => map(spawn) == item.Map).Select(position));
        var steady = new SteadySpots(objects);
        foreach (var item in objects)
        {
            if (item.IsSummon || item.IsPassenger)
                continue;
            var canBeAway = MatchDistance + away(item);
            var isHomeKnown = item.Sightings.Exists(s => s.Info.Spawned);
            // (the way of one which walks away can lead past the spawns of others)
            var beginsAtHome = isHomeKnown || steady.IsHomeOf(item);
            var bounds = item.Tracks.ConvertAll(t => TrackBounds.Of(t.Points));
            foreach (var spawn in spawnsOf(item.Entry))
            {
                if (map(spawn) != item.Map || !item.CanBeIn(phases(spawn)))
                    continue;
                var at = position(spawn);
                var distance = float.MaxValue;
                foreach (var (_, info) in item.Sightings)
                    if (info.HomePosition is { } p && (!isHomeKnown || info.Spawned))
                        distance = Math.Min(distance, Vector3.Distance(at, new Vector3(p[0], p[1], p[2])));
                // a patrol: the spawn is somewhere on its way
                var near = MatchDistance + wander(spawn);
                var limit = Math.Max(near, canBeAway);
                // (where it appeared is its home: a spawn far from there is another one, even beside the way)
                var isOnWay = !beginsAtHome || distance <= FarFromHome;
                for (int i = 0; i < bounds.Count && isOnWay; ++i)
                    if (bounds[i].CanBeWithin(limit, at))
                        distance = Math.Min(distance, PatrolPathFinder.DistanceTo(item.Tracks[i].Points, at));
                if (distance <= limit && (distance <= SharedSpots.SameSpot || !occupied.IsTakenFrom(item, at)))
                    pairs.Add((distance + (distance > near ? WandererPenalty : 0) + PhasePenalty(item.Sightings.Select(s => s.Info.Phases).FirstOrDefault(p => p != null), phases(spawn)), item, spawn));
            }
        }

        var taken = new Dictionary<uint, List<SniffedObject>>();
        var assigned = new Dictionary<SniffedObject, float>();
        foreach (var (distance, item, spawn) in pairs.OrderBy(p => p.distance).ThenBy(p => guid(p.spawn)))
        {
            if (assigned.TryGetValue(item, out var best))
            {
                if (distance - best < 0.5f)
                    item.AlternativeSpawns.Add(guid(spawn));
                continue;
            }
            if (!taken.TryGetValue(guid(spawn), out var owners))
                owners = taken[guid(spawn)] = new List<SniffedObject>();
            // (or one stood exactly there, and this one appeared somewhere else: no respawn of it)
            if (owners.Any(o => Overlap(o, item)) || distance > MatchDistance && item.Sightings.Exists(s => s.Info.Spawned) && owners.Any(o => o.Moves == 0 && assigned[o] <= SharedSpots.SameSpot))
                continue;
            owners.Add(item);
            assigned[item] = distance;
            assign(item, spawn);
        }
    }

    /// <summary>Both were there at the same time, so they are two creatures and not one seen again. In two copies of the world the same one is there twice.</summary>
    public static bool Overlap(SniffedObject a, SniffedObject b)
    {
        if (a.Shard != b.Shard)
            return false;
        foreach (var (sniffA, infoA) in a.Sightings)
        foreach (var (sniffB, infoB) in b.Sightings)
            if (sniffA == sniffB && !IsGoneBy(infoA, infoB) && !IsGoneBy(infoB, infoA))
                return true;
        return false;

        // (one packet takes the first away and brings the second, e.g. when the phase of the player changes)
        static bool IsGoneBy(SniffObjectInfo first, SniffObjectInfo second) =>
            first.LastAlivePacket < second.FirstPacket || first.LastAlivePacket == second.FirstPacket && first.FirstPacket < second.FirstPacket;
    }
}
