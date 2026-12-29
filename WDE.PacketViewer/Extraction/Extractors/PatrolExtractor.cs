using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.Movement;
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
    /// <summary>So close to the path a spawn is on it.</summary>
    private const float OnPath = 3;

    private readonly PatrolPathWriter writer;
    private readonly SpawnPaths paths;
    private readonly IDbcSpellService spells;
    private readonly SpawnFormationsLoader formations;
    private readonly ScriptedPaths scripts;
    private readonly ISniffScriptUsageProvider? scriptUsage;

    public PatrolExtractor(ICachedDatabaseProvider database, IEnumerable<ICreaturePathAttachmentProvider> attachments, PatrolPathWriter writer,
        IDbcSpellService spells, SpawnFormationsLoader formations, IEnumerable<ISniffScriptUsageProvider> scriptUsage)
    {
        this.writer = writer;
        this.spells = spells;
        this.formations = formations;
        this.scriptUsage = scriptUsage.FirstOrDefault();
        paths = new SpawnPaths(database, attachments.ToList());
        scripts = new ScriptedPaths(database);
    }

    public string Kind => "patrol";
    public string Description => "Waypoint paths of patrolling creatures (loops, back and forth, or the part which was seen). The ones which walk together are in the kind '" + FormationExtractor.KindName + "'";

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var walkers = context.Creatures.Where(c => !c.IsSummon && c.WasAlreadyThere && c.Tracks.Count > 0 && c.RandomRatio <= RandomMovementRatio);
        var stops = new PathStopReader(context.Sniffs, spells);
        var walkTogether = await context.FormationsOf(formations);
        // they get one path for all of them
        var inFormation = context.SeenFormations.SelectMany(f => f.Spawns).ToHashSet();
        var withoutSpawn = new Dictionary<uint, List<Walker>>();
        foreach (var group in walkers.GroupBy(c => c.DatabaseGuid is { } guid ? "db" + guid : c.GuidString))
        {
            token.ThrowIfCancellationRequested();
            var units = group.ToList();
            if (PatrolPathFinder.Find(units.SelectMany(u => u.Tracks).ToList()) is not { } path)
                continue;

            if (path.Confidence != ExtractionConfidence.High && !context.OnlyEntry.HasValue && context.WanderDistances.Explains(units))
                continue;

            // it walks because of a player, a scene does that; or its script lets it run away and removes it
            if (path.Shape == PatrolShape.Partial && (context.EscortedEntries.Contains(units[0].Entry) || path.IsRun && units.TrueForAll(Visitors.Left)))
                continue;

            var walker = new Walker(units, path);
            if (walker.Unit.DatabaseCreature is { } spawn)
            {
                if (!inFormation.Contains(spawn.Guid) && await OfSpawn(context, walker, spawn, stops, walkTogether) is { } candidate)
                    result.Add(candidate);
            }
            else if (context.OnlyEntry.HasValue)
                result.Add(WithoutSpawn(walker));
            else if (withoutSpawn.TryGetValue(walker.Unit.Entry, out var others))
                others.Add(walker);
            else
                withoutSpawn[walker.Unit.Entry] = [walker];
        }
        result.AddRange(withoutSpawn.Values.Select(WithoutSpawns));
    }

    /// <returns>null = the spawn has a path already, or needs none</returns>
    private async Task<SniffCandidate?> OfSpawn(SniffExtractionContext context, Walker walker, ICreature spawn, PathStopReader stops, SpawnFormations walkTogether)
    {
        var (unit, path) = (walker.Unit, walker.Path);
        if (walkTogether.IsFollower(spawn.Guid) || context.OnlyEntry == null && IsProbablyNoPath(path, spawn))
            return null;
        var existing = (await paths.Of(spawn, walkTogether))?.Points;
        if (existing is { Count: > 1 } && !context.IncludeExisting)
            return null;

        var points = writer.PointsOf(path, new Vector3(spawn.X, spawn.Y, spawn.Z));
        // others which were seen get spawns of their own
        var ofEntry = !context.Creatures.Exists(c => c.Entry == spawn.Entry && c is { DatabaseGuid: null, IsSummon: false, IsPassenger: false, WasAlreadyThere: true })
                      && await writer.IsOfEntry(spawn, context.CreatureSpawns[spawn.Entry]);
        var notes = NotesOf(walker, points, existing, stops);
        // it says how fast it goes, too
        var speedNote = writer.SpeedNote(path, spawn.Entry, scriptUsage == null ? null : await scriptUsage.RunsFromSpawn(spawn.Entry, spawn.Guid));
        if (speedNote != null)
            notes.Add(speedNote);
        else if (path.IsRun)
            notes.Add($"It runs ({path.Speed:0.#} yd/s)");
        if (ofEntry)
            notes.Add("The entry has a single spawn: the path is added to the entry");
        var confidence = path.Confidence;
        if (await scripts.WalksByScript(spawn))
        {
            confidence = ExtractionConfidence.Low;
            notes.Add("Its script starts a path already: with this one it would walk on two at once");
        }
        if (await OtherWithPath(context, walker, walkTogether) is { } other)
        {
            confidence = ExtractionConfidence.Low;
            notes.Add($"The spawn {other} at the same place has a path already: probably that one was seen");
        }

        if (path.Confidence != ExtractionConfidence.Low && Twins(context, walker, spawn) is { Count: > 0 } twins)
            notes.Add($"{twins.First(ShownItems.InNote, t => $"Spawn {t.Guid}", ", ")} of the entry {(twins.Count == 1 ? "stands" : "stand")} on this path and {(twins.Count == 1 ? "was" : "were")} not seen: " +
                      "probably the same creature was added more than once, delete what is too much");

        return new SniffCandidate
        {
            Id = $"patrol:{spawn.Guid}", Kind = Kind, Entry = unit.Entry, DatabaseGuid = spawn.Guid, SniffGuids = walker.Guids, Packets = walker.Packets,
            Notes = notes, Confidence = confidence, Details = Details(path, points),
            Title = $"{walker.Name}: {(path.CircleRadius() is { } radius ? $"a circle of {radius:0} yd" : $"{ShapeName(path.Shape)} path")}, {points.Count} points, {path.Length:0} yd",
            CreateQuery = _ => writer.Write(spawn, path, unit.Name, ofEntry),
            Preview = new SniffPreview.Path(spawn.Map, spawn.Entry, spawn.Guid, ofEntry, PatrolPathWriter.CommentOf(unit.Name, spawn, ofEntry), PatrolPathWriter.Preview(path, spawn),
                path.IsCyclic ? writer.MovementOf(path) : MovementType.Waypoint, path.IsCyclic)
        };
    }

    /// <summary>Other spawns of the entry which are on the path, though nobody saw a creature of them: the place where a walker is seen depends on the time.</summary>
    private static List<ICreature> Twins(SniffExtractionContext context, Walker walker, ICreature spawn)
    {
        var seen = context.Creatures.Where(c => c.Entry == spawn.Entry).Select(c => c.DatabaseGuid).ToHashSet();
        return context.CreatureSpawns[spawn.Entry].Where(s => s.Guid != spawn.Guid && s.Map == spawn.Map && s.MovementType == MovementType.Idle && !seen.Contains(s.Guid)
            && !walker.Unit.AlternativeSpawns.Contains(s.Guid) && PatrolPathFinder.DistanceTo(walker.Path.Points, new Vector3(s.X, s.Y, s.Z)) <= OnPath).ToList();
    }

    /// <summary>Another spawn which the creature can be as well, and which walks. null = there is none.</summary>
    private async Task<uint?> OtherWithPath(SniffExtractionContext context, Walker walker, SpawnFormations walkTogether)
    {
        foreach (var guid in walker.Unit.AlternativeSpawns)
            if (context.CreatureSpawns[walker.Unit.Entry].FirstOrDefault(s => s.Guid == guid) is { } spawn && await paths.Of(spawn, walkTogether) is { Points.Count: > 1 })
                return guid;
        return null;
    }

    /// <summary>What was seen fits as well to one which only wanders, or which was sent somewhere once.</summary>
    private static bool IsProbablyNoPath(PatrolPath path, ICreature spawn) =>
        path.Confidence == ExtractionConfidence.Low && (spawn.MovementType == MovementType.Random || path.Shape == PatrolShape.Partial && path.Length < LeastPartYards);

    /// <param name="walker">with a spawn in the database</param>
    /// <param name="points">the new path</param>
    /// <param name="existing">the path in the database, null = none</param>
    /// <param name="stops">tells what it does on the way</param>
    private static List<string> NotesOf(Walker walker, List<TrackPoint> points, IReadOnlyList<SpawnPathPoint>? existing, PathStopReader stops)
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
        if (walker.Unit.AlternativeSpawns.Count > 0)
            notes.Add($"Other spawns of the entry at the same place: {string.Join(", ", walker.Unit.AlternativeSpawns)}");

        if (existing is not { Count: > 1 })
        {
            if (stops.Read(walker.Units) is { Count: > 0 } busy)
                notes.Add($"It does something at {busy.Count} of its stops: add the path, then look for the scripts of its points (kind '{PathScriptExtractor.KindName}')");
        }
        else if (existing.Any(p => p.HasScript))
            notes.Add("Points of the path in the database start scripts: the new points have none, set them again");
        return notes;
    }

    private SniffCandidate WithoutSpawn(Walker walker) => new()
    {
        Id = $"patrol:{walker.Unit.GuidString}", Kind = Kind, Entry = walker.Unit.Entry, SniffGuids = walker.Guids, Packets = walker.Packets,
        Notes = [walker.Path.Reason, "The database has no spawn at its place: add the spawn first (kind 'spawn')"],
        Title = $"{walker.Name}: a path, but no spawn there", Confidence = ExtractionConfidence.Low, Details = Details(walker.Path, walker.Path.Points)
    };

    /// <summary>One line per entry: a walker without a spawn has nothing to apply yet.</summary>
    private SniffCandidate WithoutSpawns(List<Walker> walkers) => new()
    {
        Id = $"patrol:entry{walkers[0].Unit.Entry}", Kind = Kind, Entry = walkers[0].Unit.Entry, Confidence = ExtractionConfidence.Low,
        SniffGuids = walkers.Select(w => w.Unit.GuidString).Take(SniffCandidate.MaxGuids).ToList(), Packets = walkers.SelectMany(w => w.Packets).Order().Take(SniffCandidate.MaxPackets).ToList(),
        Title = $"{walkers[0].Name}: {(walkers.Count == 1 ? "a path" : $"{walkers.Count} paths")}, but no spawn there",
        Notes =
        [
            "The database has no spawns at their places: add them first (kind 'spawn'), then look for the paths again"
        ],
        Details = walkers.Take(SniffCandidate.MaxGuids).Select(w => new
        {
            guid = w.Unit.GuidString, shape = w.Path.Shape.ToString(), length = w.Path.Length, points = w.Path.Points.Count
        }).ToList()
    };

    /// <summary>A creature with the path which it walked.</summary>
    /// <param name="units">the same creature, once for each time it was in sight</param>
    /// <param name="path">of all of them</param>
    private sealed class Walker(List<SniffedObject> units, PatrolPath path)
    {
        public List<SniffedObject> Units => units;
        public SniffedObject Unit => units[0];
        public PatrolPath Path => path;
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
