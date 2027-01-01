using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Parameters;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>The paths of patrolling spawns, for spawns which have none.</summary>
[AutoRegister]
[SingleInstance]
public class PatrolExtractor : ISniffCandidateExtractor
{
    public const float RandomMovementRatio = 0.65f;
    /// <summary>A shorter part of a path is of no use.</summary>
    private const float LeastPartYards = 40;

    private readonly ICachedDatabaseProvider database;
    private readonly PatrolPathWriter writer;
    private readonly SpawnPaths paths;
    private readonly IParameterFactory parameters;
    private readonly IDbcSpellService spells;
    private readonly SpawnFormationsLoader formations;
    private readonly ScriptedPaths scripts;
    private readonly ISniffScriptUsageProvider? scriptUsage;
    private readonly IScriptedSummonsProvider? summons;
    private readonly ISniffScriptDraftWriter? scriptWriter;
    private readonly ISniffScriptComposer? composer;

    public PatrolExtractor(ICachedDatabaseProvider database, IEnumerable<ICreaturePathAttachmentProvider> attachments, PatrolPathWriter writer,
        IDbcSpellService spells, SpawnFormationsLoader formations, IEnumerable<ISniffScriptUsageProvider> scriptUsage, IEnumerable<IScriptedSummonsProvider> summons, IParameterFactory parameters,
        IEnumerable<ISniffScriptDraftWriter> scriptWriters, IEnumerable<ISniffScriptComposer> composers)
    {
        composer = composers.FirstOrDefault();
        scriptWriter = scriptWriters.FirstOrDefault();
        this.writer = writer;
        this.parameters = parameters;
        this.database = database;
        this.spells = spells;
        this.formations = formations;
        this.scriptUsage = scriptUsage.FirstOrDefault();
        this.summons = summons.FirstOrDefault();
        paths = new SpawnPaths(database, attachments.ToList());
        scripts = new ScriptedPaths(database);
    }

    public const string KindName = "patrol";

    public string Kind => KindName;
    public string Description => "Waypoint paths of patrolling creatures (loops, back and forth, or the part which was seen). The ones without a spawn get it with their path in the kind 'spawn'. The ones which walk together are in the kind '" + FormationExtractor.KindName + "'";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        // somebody else led them, also on a move which goes on after it
        var charmed = context.Sniffs.SelectMany(s => s.Events).Where(e => e is { Type: SniffEventType.AuraApplied, IsOfCreature: true, Guid: not null, Spell: { } aura } && spells.IsCharm(aura)).Select(e => e.Guid!).ToHashSet();
        var walkers = context.Creatures.Where(c => !charmed.Contains(c.GuidString) && !c.IsSummon && c.WasAlreadyThere && c.Tracks.Count > 0 && c.RandomRatio <= RandomMovementRatio);
        var stops = new PathStopReader(context.Sniffs, spells, context.StopHabitsOf);
        var walkTogether = await context.FormationsOf(formations);
        // they get one path for all of them
        var inFormation = context.SeenFormations.SelectMany(f => f.Spawns).ToHashSet();
        // spawns whose creature was only seen elsewhere on its path
        var given = new HashSet<uint>();
        var boarded = RidersOf(context.Sniffs);
        var groups = walkers.GroupBy(c => c.DatabaseGuid is { } guid ? "db" + guid : c.GuidString).Select(g => g.ToList()).ToList();
        var routes = new SharedRoutes(groups);
        var rests = new RestsBetweenLaps(context.Sniffs, context.Creatures);
        // what all of an entry do is told once
        var toldRests = new HashSet<uint>();
        var passing = new List<Walker>();
        foreach (var units in groups)
        {
            token.ThrowIfCancellationRequested();
            if (context.GoesToThings(units[0].Entry) || PatrolPathFinder.Find(units) is not { } path)
                continue;

            if (path.Confidence != ExtractionConfidence.High && !context.OnlyEntry.HasValue && context.WanderDistances.Explains(units))
                continue;

            // it walks because of a player, a scene does that; or its script lets it run away and removes it; or it goes home from where a vehicle brought it, or brings its rider away
            if (path.Shape == PatrolShape.Partial && (context.WalksForPlayer(units[0].Entry) || path.IsRun && units.TrueForAll(Visitors.Left) || units.TrueForAll(GotOffVehicle) || units.TrueForAll(u => boarded.Contains(u.GuidString))))
                continue;

            var shared = routes.Close(units, path);
            if (shared == null && PatrolPathFinder.IsZigzag(path))
                continue;
            var walker = new Walker(units, shared?.Path ?? path) { SharedWith = shared?.Others ?? 0, Rest = path.IsCyclic ? rests.Of(units[0].Entry) : null };
            if (walker.Rest != null && toldRests.Contains(walker.Unit.Entry) && !context.OnlyEntry.HasValue)
                continue;
            if (walker.Unit.DatabaseCreature is { } spawn)
            {
                if (!inFormation.Contains(spawn.Guid) && await OfSpawn(context, walker, spawn, stops, walkTogether) is { } candidate)
                {
                    result.Add(candidate);
                    if (walker.Rest != null)
                        toldRests.Add(spawn.Entry);
                }
            }
            else if (walker.Path is { Shape: not PatrolShape.Partial, Confidence: > ExtractionConfidence.Low } && WalkedSpawns.Find(context, walker.Unit, walker.Path).Find(s => !given.Contains(s.Guid)) is { } onPath)
            {
                given.Add(onPath.Guid);
                if (await OfSpawn(context, walker, onPath, stops, walkTogether) is { } candidate)
                    result.Add(candidate);
            }
            else if (context.OnlyEntry.HasValue)
            {
                var (isSummoned, isOnTransport) = (summons != null && (await summons.Load()).Contains(false, walker.Unit.Entry), IsOnTransport(context, walker.Unit));
                if (walker.Path.Shape == PatrolShape.Partial && !isSummoned && !isOnTransport)
                    passing.Add(walker);
                else
                    result.Add(WithoutSpawn(walker, isSummoned, isOnTransport));
            }
        }
        if (passing.Count > MostPassing)
            result.Add(Passing(passing));
        else
            result.AddRange(passing.Select(walker => WithoutSpawn(walker, false, false)));
    }

    /// <summary>More of them are one suggestion: they only walked by, and nothing can be written for them.</summary>
    private const int MostPassing = 3;

    /// <param name="walkers">of one entry, without spawns in the database, which were only seen on a part of their way</param>
    private SniffCandidate Passing(List<Walker> walkers) => new()
    {
        Id = $"patrol:passing:{walkers[0].Unit.Entry}", Kind = Kind, Entry = walkers[0].Unit.Entry, SniffGuids = [.. walkers.SelectMany(w => w.Guids).Take(SniffCandidate.MaxGuids)],
        Packets = [.. walkers.SelectMany(w => w.Packets).Order().Take(SniffCandidate.MaxPackets)], Confidence = ExtractionConfidence.Low,
        Title = $"{walkers[0].Name}: {walkers.Count.Creatures()} walked by, but the database has no spawns there",
        Notes = ["Only a part of the way of each was seen, so no path can be written. The kind 'spawn' of the entry tells if they are probably some of the database which stand somewhere else, or new ones. sniff_paths shows the way of each"]
    };

    /// <summary>All creatures on which another creature gets while they are in sight, and the ones which get on: a script lets them do it, and go away.</summary>
    private static HashSet<string> RidersOf(IReadOnlyList<SniffEventCollector> sniffs)
    {
        var guids = new HashSet<string>();
        var appeared = new Dictionary<string, long>();
        foreach (var e in sniffs.SelectMany(s => s.Events))
            if (e is { Type: SniffEventType.Spawn or SniffEventType.InRange, IsOfCreature: true, Guid: { } seen })
                appeared[seen] = e.TimeMs;
            else if (e is { Type: SniffEventType.VehicleEnter, IsOfCreature: true, Guid: { } rider, Target: { } vehicle })
                guids.UnionWith([rider, vehicle]);
            // (of a rider which is out of sight. Who had its rider already is a mounted patrol)
            else if (e is { Type: SniffEventType.AuraApplied, IsOfCreature: true, Spell: SpellClicks.RideVehicle, Guid: { } carrier, Target: { } caster } && caster != carrier
                     && appeared.TryGetValue(carrier, out var since) && e.TimeMs > since)
                guids.Add(carrier);
        return guids;
    }

    private static bool GotOffVehicle(SniffedObject unit) => unit.Sightings.Exists(s => s.Info.EventCounts.ContainsKey(SniffEventType.VehicleExit));

    /// <summary>The path of a spawn: the one of the walker, or an unseen one which stands on its path.</summary>
    /// <returns>null = the spawn has a path already, or needs none</returns>
    private async Task<SniffCandidate?> OfSpawn(SniffExtractionContext context, Walker walker, ICreature spawn, PathStopReader stops, SpawnFormations walkTogether)
    {
        var (unit, path) = (walker.Unit, walker.Path);
        var isRatherWandering = IsProbablyNoPath(path, spawn) || IsPartOfWandering(path, context.CreatureSpawns[spawn.Entry]) || path.Confidence != ExtractionConfidence.High && context.WanderDistances.Explains(walker.Units);
        if (walkTogether.IsFollower(spawn.Guid) || context.OnlyEntry == null && isRatherWandering)
            return null;
        var home = new Vector3(spawn.X, spawn.Y, spawn.Z);
        if (context.OnlyEntry == null && path.IsRunTo(home) || path.Shape == PatrolShape.Partial && WayHome.AreAll(context.Sniffs, walker.Units, home))
            return null;
        var existing = (await paths.Of(spawn, walkTogether, context.Addons))?.Points;
        if (existing is { Count: > 1 } && !context.IncludeExisting)
            return null;

        var points = writer.PointsOf(path, new Vector3(spawn.X, spawn.Y, spawn.Z));
        // others which were seen get spawns of their own
        var ofEntry = !context.Creatures.Exists(c => c.Entry == spawn.Entry && c is { DatabaseGuid: null, IsSummon: false, IsPassenger: false, WasAlreadyThere: true })
                      && await writer.IsOfEntry(spawn, context.CreatureSpawns[spawn.Entry]);
        var isKnown = existing is { Count: > 1 } && PathOwner.IsInDatabase(path, points, existing);
        var notes = NotesOf(walker, points, isKnown ? null : existing);
        if (isRatherWandering)
            notes.Insert(0, $"Rather no path: wandering around explains what was seen as well. It is only shown because this entry was asked for. Don't apply it together with a suggestion of the kind '{RandomMovementExtractor.CandidateKind}' for the same spawn");
        if (existing is not { Count: > 1 } && context.StopHabitsOf(spawn.Entry) is { Count: > 0 } habits)
            notes.Add($"The creatures of the entry do the same at all their stops: {string.Join(", ", habits.Select(Describe))}. The points of the path need scripts for that");
        notes.AddRange(await DeedsOnTheWay(context, walker, spawn));
        // it says how fast it goes, too
        var runsByScript = scriptUsage == null ? null : await scriptUsage.RunsFromSpawn(spawn.Entry, spawn.Guid);
        var speedNote = writer.SpeedNote(path, spawn.Entry, runsByScript);
        if (speedNote != null)
            notes.Add(speedNote);
        else if (writer.Runs(path, spawn.Entry))
            notes.Add($"It runs ({path.Speed:0.#} yd/s)");
        if (ofEntry)
            notes.Add("The entry has a single spawn: the path is added to the entry");
        var verdict = new SuggestionVerdict();
        verdict.AtMost(path.Confidence);
        await Judge(context, walker, spawn, existing is { Count: > 1 }, stops, walkTogether, verdict);
        if (isKnown)
            verdict.OnlyTell($"The path of {existing!.Count} points which the spawn has goes the same way{(path.Shape == PatrolShape.Partial ? ", only a part of it was seen" : "")}: nothing is written, it would lose the rest");
        else if (existing is { Count: > 1 } && PathOwner.LostStop(walker.Units.SelectMany(u => u.Tracks), points, existing) is { } lost)
            verdict.OnlyTell($"The path of {existing.Count} points which the spawn has waits at {lost.X:0.#} {lost.Y:0.#} {lost.Z:0.#}, where it was seen standing as well, and this one doesn't: nothing is written, compare them by hand");
        notes.AddRange(verdict.Notes);
        var drafts = existing is { Count: > 1 } ? [] : await AtStops(walker, spawn, points, ofEntry, stops, verdict.IsOnlyTold, notes);
        if (unit.DatabaseCreature == null && context.WalkCompanions.Of(unit.GuidString) is { } companion)
            notes.Add(companion.Describe(false));
        List<ICreature> onPath = path.Confidence == ExtractionConfidence.Low ? [] : WalkedSpawns.Doubles(context, unit, path, spawn.Guid);
        var unseen = onPath.ToLookup(s => WalkedSpawns.AreSideBySide(new Vector3(s.X, s.Y, s.Z), new Vector3(spawn.X, spawn.Y, spawn.Z)));
        if (unseen[true].ToList() is { Count: > 0 } beside)
            notes.Add($"{beside.First(ShownItems.InNote, s => $"Spawn {s.Guid}", ", ")} of the entry {(beside.Count == 1 ? "stands" : "stand")} right beside this one and {(beside.Count == 1 ? "was" : "were")} not seen: " +
                      "probably they walk together, then they need a formation");
        if (unseen[false].ToList() is { Count: > 0 } twins)
            notes.Add($"{twins.First(ShownItems.InNote, t => $"Spawn {t.Guid}", ", ")} of the entry {(twins.Count == 1 ? "has its" : "have their")} place on this path and {(twins.Count == 1 ? "was" : "were")} not seen: " +
                      "probably the same creature was added more than once, delete what is too much");

        return new SniffCandidate
        {
            Id = $"patrol:{spawn.Guid}", Kind = Kind, Entry = unit.Entry, DatabaseGuid = spawn.Guid, SniffGuids = walker.Guids, Packets = walker.Packets,
            Notes = notes, Confidence = verdict.Confidence, Details = Details(path, points), Drafts = drafts, HasWholeScripts = composer != null && drafts.Count > 0, NeedsQueryFirst = drafts.Count > 0,
            Title = $"{walker.Name}: {(path.CircleRadius() is { } radius ? $"a circle of {radius:0} yd" : $"{ShapeName(path.Shape)} path")}, {points.Count} points, {path.Length:0} yd",
            CreateQuery = verdict.IsOnlyTold ? null : _ => writer.Write(spawn, path, unit.Name, ofEntry, runsByScript: runsByScript),
            Preview = new SniffPreview.Path(spawn.Map, spawn.Entry, spawn.Guid, ofEntry, PatrolPathWriter.CommentOf(unit.Name, spawn, ofEntry), PatrolPathWriter.Preview(path, spawn),
                path.IsCyclic ? writer.MovementOf(path) : MovementType.Waypoint, path.IsCyclic)
        };
    }

    /// <summary>What speaks against the path.</summary>
    /// <param name="context">the sniffs</param>
    /// <param name="walker">with the path</param>
    /// <param name="spawn">which would get it</param>
    /// <param name="hasPath">the spawn has one already</param>
    /// <param name="stops">tells what it does on the way</param>
    /// <param name="walkTogether">the formations of the database</param>
    /// <param name="verdict">gets it</param>
    private async Task Judge(SniffExtractionContext context, Walker walker, ICreature spawn, bool hasPath, PathStopReader stops, SpawnFormations walkTogether, SuggestionVerdict verdict)
    {
        var path = walker.Path;
        if (walker.Rest is { } rest)
            verdict.OnlyTell(rest.Describe());
        if (walker.SharedWith > 0)
            verdict.AtMost(ExtractionConfidence.Medium, $"This one was only seen on a part of the path. {walker.SharedWith} {(walker.SharedWith == 1 ? "other" : "others")} of the entry went the same way and showed the rest");
        if (walker.Unit.DatabaseGuid != spawn.Guid)
            verdict.AtMost(ExtractionConfidence.Medium, $"The creature was seen far from all spawns, but the spawn {spawn.Guid} stands on its path and was not seen: it gets the path");
        else if (PathOwner.WhoStandsThere(context.Sniffs, context.Creatures, spawn.Guid, walker.Units) is { } standing)
            verdict.OnlyTell($"No path is written: another one of the entry ({standing.GuidString}) stands at the spawn and doesn't walk. The one with the path is no known spawn, or a script or an event brings it");
        else if (path.Shape != PatrolShape.Partial && PathOwner.YardsBeside(path, new Vector3(spawn.X, spawn.Y, spawn.Z)) is { } yards)
            verdict.AtMost(ExtractionConfidence.Medium, $"The spawn is {yards:0} yd beside the path: it is the closest one, but it can be another creature. If it is this one, move the spawn to the path");
        if (walker.Units.SelectMany(u => u.Sightings).Select(s => HomeTrips.Of([.. context.Sniffs[s.Sniff].EventsByGuid[s.Info.Guid]])?.DescribeErrands()).FirstOrDefault(d => d != null) is { } errands)
            verdict.OnlyTell(errands);
        if (await scripts.WhyWithout(spawn) is { } whyWithout)
            verdict.OnlyTell(whyWithout);
        else if (await scripts.WhatNeedsPause(spawn) is { } needsPause)
            verdict.AtMost(ExtractionConfidence.Medium, needsPause);
        if (path.WasWalkedOnce && !hasPath && stops.BusyStopsOfScene(walker.Units) is { } busy)
            verdict.AtMost(ExtractionConfidence.Low, $"It went this way only once, and did something at {busy} of its stops: rather a scene than a path which it walks again and again, see the kind '{SceneExtractor.KindName}'");
        if (RunsAfterSpawn.Are(walker.Units, path, context.Creatures.Where(c => c.Entry == spawn.Entry)))
            verdict.OnlyTell("No path is written: it appeared, went this way once and never back, like others of the entry. An event of the spawn sends it there, a path would bring it back again and again");
        if (path.Shape == PatrolShape.Partial && CommonDeparture.Find(context.Sniffs, walker.Units) is { } departure)
            verdict.OnlyTell(departure.Describe());
        if (await OtherWithPath(context, walker, walkTogether) is { } other)
        {
            var note = $"The spawn {other.Guid} {(other.IsNear ? "at the same place" : "of the entry")} has a path already: probably that one was seen";
            if (other.IsSamePath)
                verdict.OnlyTell($"{note}. Its path goes the same way, so nothing is written: two would walk on it");
            else
                verdict.AtMost(ExtractionConfidence.Low, note);
        }
    }

    /// <summary>What the points of a path can't do on their own, and what the addon of the spawn has to leave to them.</summary>
    /// <param name="context">the sniffs</param>
    /// <param name="walker">with the path</param>
    /// <param name="spawn">which gets it</param>
    private async Task<List<string>> DeedsOnTheWay(SniffExtractionContext context, Walker walker, ICreature spawn)
    {
        var notes = new List<string>();
        var events = walker.Units.SelectMany(u => u.Sightings).SelectMany(s => context.Sniffs[s.Sniff].EventsByGuid[s.Info.Guid]).Where(e => e.InCombat != true).ToList();
        if (events.Where(e => e is { Type: SniffEventType.Jump, Position: not null }).ToList() is { Count: > 0 } jumps)
            notes.Add($"It jumps on its way: {jumps.DistinctBy(e => ScenePosition.Of(e.Position)).ToList().First(ShownItems.InNote, e => $"at {ScenePosition.Of(e.Position)} (packet {e.Packet})", ", ")}. A path only walks there: the points need a jump of a script");
        var always = (await context.Addons.Of(spawn)).AuraSpells();
        always.IntersectWith(context.SwitchedAuras.Of(walker.Units));
        if (events.Where(e => e is { Type: SniffEventType.AuraRemoved, Spell: { } spell } && always.Contains(spell)).ToList() is { Count: > 0 } lost)
            notes.Add($"It has {spells.Named(lost.Select(e => e.Spell!.Value).Distinct())} only on a part of its way (it loses it in the packets {lost.First(ShownItems.InNote, e => $"{e.Packet}", ", ")}), but the addon gives it for always: " +
                      "better take it out there and let scripts of the points switch it");
        return notes;
    }

    private string Describe(StopHabit habit)
    {
        var what = habit.Step switch
        {
            { Kind: SceneStepKind.StandState, Id: var state } => $"stand state {parameters.Named("StandStateParameter", state)}",
            { Kind: SceneStepKind.EmoteState, Id: var state } => $"emote state {new EmoteNames(parameters).Of(state)}",
            _ => $"emote {new EmoteNames(parameters).Of(habit.Step.Id)}"
        };
        return $"{what} {((long)habit.Ms).Seconds()} {(habit.IsBeforeLeaving ? "before they go" : "after they come")} (seen {habit.Times} times)";
    }

    /// <param name="Guid">of the spawn</param>
    /// <param name="IsSamePath">the creature never left that path, and nobody else was seen on it at the same time</param>
    /// <param name="IsNear">the creature was seen at the spawn, otherwise only the path tells</param>
    private readonly record struct SpawnWithPath(uint Guid, bool IsSamePath, bool IsNear = true);

    /// <summary>Another spawn which the creature can be as well, and which walks. null = there is none.</summary>
    private async Task<SpawnWithPath?> OtherWithPath(SniffExtractionContext context, Walker walker, SpawnFormations walkTogether)
    {
        foreach (var guid in walker.Unit.AlternativeSpawns)
            if (context.CreatureSpawns[walker.Unit.Entry].FirstOrDefault(s => s.Guid == guid) is { } spawn && await paths.Of(spawn, walkTogether, context.Addons) is { Points.Count: > 1 } path)
                return new SpawnWithPath(guid, IsSamePath(guid, path));
        // (one on a big circle can be seen far away from its spawn; a part of a path is on others by chance)
        if (walker.Path.Shape != PatrolShape.Partial)
            foreach (var spawn in context.CreatureSpawns[walker.Unit.Entry].Where(s => s.Guid != walker.Unit.DatabaseGuid && s.Map == walker.Unit.Map && s.MovementType.HasPath() && walker.Unit.CanBeIn(s.PhaseId)
                         && PathOwner.YardsBeside(walker.Path, new Vector3(s.X, s.Y, s.Z)) == null))
                if (await paths.Of(spawn, walkTogether, context.Addons) is { Points.Count: > 1 } path && IsSamePath(spawn.Guid, path))
                    return new SpawnWithPath(spawn.Guid, true, false);
        return null;

        bool IsSamePath(uint guid, SpawnPath path) => PathOwner.IsOn(walker.Path, [.. path.Points.Select(p => p.Position)])
            && !context.Creatures.Exists(c => c.DatabaseGuid == guid && walker.Units.Exists(u => u != c && SniffExtractionContext.Overlap(u, c)));
    }

    /// <summary>What was seen fits as well to one which only wanders, or which was sent somewhere once.</summary>
    private static bool IsProbablyNoPath(PatrolPath path, ICreature spawn) =>
        path.Confidence != ExtractionConfidence.High && spawn is { MovementType: MovementType.Random, WanderDistance: > 0 } && IsAround(path, spawn) ||
        path.Confidence == ExtractionConfidence.Low && (path.IsWandering || path.IsMostlyElsewhere || spawn.MovementType == MovementType.Random || path.Shape == PatrolShape.Partial && path.Length < LeastPartYards);

    /// <summary>In percent of the spawns of the entry.</summary>
    private const int MostSpawns = 80;

    /// <summary>Only a part was seen, and nearly all others of the entry wander: a way to ever new places is no path.</summary>
    private static bool IsPartOfWandering(PatrolPath path, IReadOnlyList<ICreature> ofEntry) => path is { Confidence: ExtractionConfidence.Low, Shape: PatrolShape.Partial } &&
        Amounts.IsAtLeast(ofEntry.Count(s => s.MovementType == MovementType.Random), ofEntry.Count, MostSpawns);

    /// <summary>In yards: the spawn is not exactly in the middle of the places it goes to.</summary>
    private const float BesideArea = 2;

    /// <summary>All of the path is where the spawn wanders in the database.</summary>
    private static bool IsAround(PatrolPath path, ICreature spawn)
    {
        var middle = path.Points.Aggregate(Vector3.Zero, (sum, p) => sum + p.Position) / path.Points.Count;
        var radius = spawn.WanderDistance + BesideArea;
        return Vector3.Distance(middle, new Vector3(spawn.X, spawn.Y, spawn.Z)) <= radius && path.Points.TrueForAll(p => Vector3.Distance(p.Position, middle) <= radius);
    }

    /// <param name="walker">with a spawn in the database</param>
    /// <param name="points">the new path</param>
    /// <param name="existing">the path in the database, null = none</param>
    private static List<string> NotesOf(Walker walker, List<TrackPoint> points, IReadOnlyList<SpawnPathPoint>? existing)
    {
        var path = walker.Path;
        var notes = new List<string> { path.Reason };
        if (existing is { Count: > 1 })
            notes.Add($"The spawn has a path of {existing.Count} points already, applying replaces it. The new points are up to " +
                      $"{points.Max(p => PatrolPathFinder.DistanceTo(existing.Select(e => new TrackPoint(e.Position)).ToList(), p.Position)):0.#} yd from it");
        if (path.Shape == PatrolShape.Partial)
            notes.Add("The end of the path was not seen: the creature would walk straight from the last point to the first one");
        if (points.Where(p => p.AtLeastMs > 0).ToList() is { Count: > 0 } left)
            notes.Add($"Nobody saw how long it stays at {left.Count} of its stops: it stood there for at least {string.Join(", ", left.Select(p => ((long)p.AtLeastMs).Seconds()))}, then it fought or was out of sight. The time can be longer");
        if (points.Where(p => p.Spread != null).DistinctBy(p => p.Position).ToList() is { Count: > 0 } uneven)
            notes.Add($"It doesn't stay equally long each time: {uneven.First(ShownItems.InNote, p => $"{new TimeRange((int)p.Spread!.Value.Shortest, (int)p.Spread.Value.Longest)} at {p.Position.X:0.#} {p.Position.Y:0.#}")}. " +
                      "A point of a path has only one time, here the one in the middle");
        if (walker.Unit.AlternativeSpawns.Count > 0)
            notes.Add($"Other spawns of the entry at the same place: {string.Join(", ", walker.Unit.AlternativeSpawns)}");

        if (existing?.Count > 1 && existing.Any(p => p.HasScript))
            notes.Add("Points of the path in the database start scripts: the new points have none, set them again");
        return notes;
    }

    /// <summary>What it does at the stops of its new path.</summary>
    /// <param name="walker">without a path in the database</param>
    /// <param name="spawn">which gets the path</param>
    /// <param name="points">of the path</param>
    /// <param name="ofEntry">all spawns of the entry get it</param>
    /// <param name="stops">tells what it does there</param>
    /// <param name="isOnlyTold">nothing writes the path</param>
    /// <param name="notes">get what the reader has to know</param>
    /// <returns>the scripts of the points</returns>
    private async Task<IReadOnlyList<SniffScriptDraft>> AtStops(Walker walker, ICreature spawn, List<TrackPoint> points, bool ofEntry, PathStopReader stops, bool isOnlyTold, List<string> notes)
    {
        // (where it only looks to one side the points have that)
        if (stops.Read(walker.Units).Where(s => s.Steps.Count > 0).ToList() is not { Count: > 0 } busy)
            return [];
        var told = $"It does something at {busy.Count} of its stops";
        if (!isOnlyTold && scriptWriter != null && await writer.AfterWrite(spawn, points, ofEntry) is { } path
            && PathScriptExtractor.OnPath(path, busy, stops.StaysOf(walker.Units)) is { Count: > 0 } onPath)
        {
            PathWithStops walked = new(path, onPath, spawn.Guid);
            List<SniffScriptDraft> drafts = [.. await scriptWriter.AtStops(spawn.Entry, [walked], notes), .. PathScriptExtractor.PointChanges(scriptWriter, [walked])];
            if (drafts.Count > 0)
            {
                notes.Add($"{told}: the drafts are the scripts of its points. Add the path first, they need its id {path.Id}");
                return composer == null ? drafts : await PathScriptExtractor.KeepExisting(composer, drafts, notes);
            }
        }
        notes.Add(isOnlyTold ? $"{told}, compare them with its script: {busy.First(ShownItems.InNote, s => $"at {s.Position.X:0.#} {s.Position.Y:0.#} {s.Position.Z:0.#} {s.DescribeSteps()}, it stays {s.StayMs.Seconds()}", "; ")}"
            : $"{told}: add the path, then look for the scripts of its points (kind '{PathScriptExtractor.KindName}')");
        return [];
    }

    private static bool IsOnTransport(SniffExtractionContext context, SniffedObject unit) =>
        context.Sniffs[unit.Sightings[0].Sniff].EventsByGuid[unit.GuidString].Any(e => e.Transport != null);

    /// <param name="walker">without a spawn in the database</param>
    /// <param name="isSummoned">by a script of the database</param>
    /// <param name="isOnTransport">which carries it</param>
    private SniffCandidate WithoutSpawn(Walker walker, bool isSummoned, bool isOnTransport) => new()
    {
        Id = $"patrol:{walker.Unit.GuidString}", Kind = Kind, Entry = walker.Unit.Entry, SniffGuids = walker.Guids, Packets = walker.Packets,
        Notes =
        [
            walker.Path.Reason, isOnTransport ? "Its points are offsets from the ship or vehicle which carries it, and no places of this map: compare them with the spawns of the entry on the map of that one"
                : isSummoned ? "A script of the database summons this creature: that script, or its own one, has to start the path. It needs no spawn"
                : "The database has no spawn at its place. See the kind 'spawn' of the entry first: it tells if this is probably one of the database which stands somewhere else (then the path is for that one), or a new one, which gets the path as well when all of it was seen"
        ],
        Title = $"{walker.Name}: {(isOnTransport ? "a path on a ship or a vehicle" : "a path, but no spawn there")}", Confidence = ExtractionConfidence.Low, Details = Details(walker.Path, walker.Path.Points)
    };

    /// <summary>A creature with the path which it walked.</summary>
    /// <param name="units">the same creature, once for each time it was in sight</param>
    /// <param name="path">of all of them</param>
    private sealed class Walker(List<SniffedObject> units, PatrolPath path)
    {
        public List<SniffedObject> Units => units;
        public SniffedObject Unit => units[0];
        public PatrolPath Path => path;
        /// <summary>So many others showed the parts of the path on which this one was not seen.</summary>
        public int SharedWith { get; init; }
        /// <summary>Of a closed path: null = it goes around for ever.</summary>
        public RestBetweenLaps? Rest { get; init; }
        public string Name { get; } = $"{units[0].Name ?? "creature"} ({units[0].Entry})";
        public List<string> Guids { get; } = units.Select(u => u.GuidString).ToList();
        public List<int> Packets { get; } = units.SelectMany(u => u.Tracks).Select(t => t.FirstPacket).Order().Take(SniffCandidate.MaxPackets).ToList();
    }

    private static string ShapeName(PatrolShape shape) => shape switch
    {
        PatrolShape.BackAndForth => "back and forth",
        PatrolShape.Partial => "a part of a",
        _ => "loop"
    };

    private static object Details(PatrolPath path, List<TrackPoint> points) => new
    {
        shape = path.Shape.ToString(),
        length = path.Length,
        speed = path.Speed,
        points = points.Select(p => new { x = p.Position.X, y = p.Position.Y, z = p.Position.Z, waitMs = p.WaitMs is > 0 ? p.WaitMs : null, o = p.Orientation }).ToList()
    };
}
