using System;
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
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Verification;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>What patrolling creatures do at the stops of the paths which the database has.</summary>
[AutoRegister]
[SingleInstance]
public class PathScriptExtractor : ISniffCandidateExtractor
{
    public const string KindName = "pathscript";
    /// <summary>Seen so many times at each stop.</summary>
    private const int ManyVisits = 4;

    private readonly ICachedDatabaseProvider database;
    private readonly IDbcSpellService spells;
    private readonly SpawnPaths paths;
    private readonly ISniffScriptDraftWriter? writer;
    private readonly SpawnFormationsLoader formations;
    private readonly ISniffScriptComposer? composer;

    public PathScriptExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IEnumerable<ICreaturePathAttachmentProvider> attachments,
        IEnumerable<ISniffScriptDraftWriter> writers, SpawnFormationsLoader formations, IEnumerable<ISniffScriptComposer> composers)
    {
        composer = composers.FirstOrDefault();
        this.formations = formations;
        this.database = database;
        this.spells = spells;
        paths = new SpawnPaths(database, attachments.ToList());
        writer = writers.FirstOrDefault();
    }

    public string Kind => KindName;
    public string Description => "What patrolling creatures do each time at the stops of their paths (lines, emotes, spells, turns), as scripts of the points, and points where they wait longer or shorter than in the database";

    /// <summary>For the reader of the suggestion.</summary>
    public sealed record SeenPath(IReadOnlyList<SeenStop> Stops, IReadOnlyList<SeenWait> Waits);
    /// <summary>What was seen at a stop, for the reader of the suggestion.</summary>
    public sealed record SeenStop(uint Spawn, IReadOnlyList<uint> Points, int Visits, IReadOnlyList<SeenStep> Steps, float? Facing);
    /// <summary>It stands there for another time than in the database.</summary>
    public sealed record SeenWait(uint Spawn, uint Point, uint DatabaseMs, uint SniffMs, int Visits);
    private readonly record struct OtherWait(SpawnPath Path, SeenWait Seen);
    public sealed record SeenStep(long AfterMs, SceneStepKind Kind, uint Id, IReadOnlyList<string> Texts);

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        if (writer == null)
            return;
        var reader = new PathStopReader(context.Sniffs, spells, context.StopHabitsOf);
        var walkTogether = await context.FormationsOf(formations);
        foreach (var ofEntry in context.Creatures.Where(c => c is { IsSummon: false, DatabaseCreature: not null, Tracks.Count: > 0 }).GroupBy(c => c.Entry))
        {
            token.ThrowIfCancellationRequested();
            var walked = new List<PathWithStops>();
            var waits = new List<OtherWait>();
            foreach (var spawn in ofEntry.GroupBy(c => c.DatabaseCreature!.Guid))
            {
                List<SniffedObject> units = [.. spawn];
                var (stops, stays) = (reader.Read(units), reader.StaysOf(units));
                if (stops.Count == 0 && stays.Count == 0 || await paths.Of(units[0].DatabaseCreature!, walkTogether, context.Addons) is not { } path)
                    continue;
                var onPath = OnPath(path, stops, stays);
                if (onPath.Count > 0)
                    walked.Add(new PathWithStops(path, onPath, spawn.Key));
                waits.AddRange(OtherWaits(path, stays, onPath, spawn.Key));
            }
            waits = [.. waits.DistinctBy(w => (w.Path.Table, w.Path.Id, w.Seen.Point))]; // (several can walk the path of the entry)
            if (walked.Count == 0 && waits.Count == 0)
                continue;
            var notes = new List<string>();
            List<SniffScriptDraft> drafts = [.. walked.Count > 0 ? await writer.AtStops(ofEntry.Key, walked, notes) : [], .. PointChanges(writer, walked),
                .. waits.Select(w => writer.ChangePoint(w.Path, w.Seen.Point, new PathPointChange(null, w.Seen.SniffMs)))];
            if (drafts.Count == 0 && !notes.Exists(DraftQuestion.Is))
                continue;
            if (composer != null)
                drafts = await KeepExisting(composer, drafts, notes);
            notes.AddRange(TooShortStays(walked));
            var notWalking = ofEntry.Select(c => c.DatabaseCreature!).DistinctBy(s => s.Guid).Where(s => !s.MovementType.HasPath() && !walkTogether.IsFollower(s.Guid)
                && (walked.Exists(w => w.Spawn == s.Guid) || waits.Exists(w => w.Seen.Spawn == s.Guid))).Select(s => s.Guid).ToList();
            if (notWalking.Count > 0)
                notes.Insert(0, DraftQuestion.Of($"the movement type of {notWalking.First(ShownItems.InNote, guid => $"spawn {guid}", ", ")} is not the one of a path: unless a script starts it, the path is never walked, and nothing here happens. Change the movement type as well"));
            notes.AddRange(waits.Select(w => $"Point {w.Seen.Point} of the path {w.Path.Id}: it waits {((long)w.Seen.DatabaseMs).Seconds()} there in the database, {((long)w.Seen.SniffMs).Seconds()} in the sniff ({w.Seen.Visits.Times()})"));
            var all = walked.SelectMany(w => w.Stops).ToList();
            result.Add(new SniffCandidate
            {
                Id = $"{KindName}:{ofEntry.Key}", Kind = Kind, Entry = ofEntry.Key, Notes = notes, Drafts = drafts, HasWholeScripts = composer != null,
                SniffGuids = [.. ofEntry.Select(c => c.GuidString).Take(SniffCandidate.MaxGuids)],
                Packets = [.. all.SelectMany(s => s.Stop.Packets).Select(p => p.Packet.Number).Order().Take(SniffCandidate.MaxPackets)],
                Confidence = all.All(s => s.Stop.Visits >= ManyVisits) && waits.All(w => w.Seen.Visits >= ManyVisits) ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                Title = $"{ofEntry.First().Name ?? "creature"} ({ofEntry.Key}): {string.Join(", ", WhatItDoes(all, waits.Count))} of its {(walked.Select(w => w.Spawn).Concat(waits.Select(w => w.Seen.Spawn)).Distinct().Count() == 1 ? "path" : "paths")}",
                Details = new SeenPath([.. walked.SelectMany(w => w.Stops.Select(s => new SeenStop(w.Spawn, s.Points, s.Stop.Visits,
                    [.. s.Stop.Steps.Select(step => new SeenStep(step.Time, step.Kind, step.Id, [.. step.Texts]))], s.Stop.Facing)))], [.. waits.Select(w => w.Seen)])
            });
        }
    }

    /// <summary>With the events of the scripts which are there: the update tools replace whole scripts.</summary>
    internal static async Task<List<SniffScriptDraft>> KeepExisting(ISniffScriptComposer composer, IReadOnlyList<SniffScriptDraft> drafts, List<string> notes)
    {
        var extended = await composer.KeepExisting(drafts);
        foreach (var (entry, count, replaced) in extended.Kept)
        {
            if (count > 0)
                notes.Add($"The draft of {entry} begins with the {(count == 1 ? "event" : $"{count} events")} which it has already: an update replaces the whole script");
            if (replaced > 0)
                notes.Add($"The draft of {entry} lacks {replaced} of the events which it has now: they only do what the draft does as well, when the same happens");
        }
        return [.. extended.Drafts];
    }

    private static IEnumerable<string> WhatItDoes(IReadOnlyCollection<StopOnPath> stops, int waits)
    {
        if (stops.Count > 0)
            yield return $"{(stops.Any(s => s.Stop.Steps.Count > 0) ? "does something" : "looks to one side")} at {stops.Count} {(stops.Count == 1 ? "stop" : "stops")}";
        if (waits > 0)
            yield return $"waits for another time at {waits} {(waits == 1 ? "point" : "points")}";
    }

    /// <summary>The points of the path where it stands longer or shorter than in the database.</summary>
    /// <param name="path">of the database</param>
    /// <param name="stays">of the sniff</param>
    /// <param name="stops">which get a time already, when they need more</param>
    /// <param name="spawn">who walks the path</param>
    private static IEnumerable<OtherWait> OtherWaits(SpawnPath path, IReadOnlyList<PathStay> stays, IReadOnlyList<StopOnPath> stops, uint spawn) =>
        from stay in stays
        let points = path.PointsAt(stay.Position)
        // (of several at one place nobody knows how they share the time, and a script can stop the creature)
        where points.Count == 1 && !points[0].HasScript && !stops.Any(s => s.Points.Contains(points[0].Id) && IsTooShort(points[0], s.Stop))
        let wait = stay.WaitInsteadOf(points[0].WaitMs)
        where wait != null
        select new OtherWait(path, new SeenWait(spawn, points[0].Id, points[0].WaitMs, wait.Value, stay.Visits));

    internal static IEnumerable<SniffScriptDraft> PointChanges(ISniffScriptDraftWriter writer, IEnumerable<PathWithStops> walked) =>
        from path in walked
        from stop in path.Stops
        from point in path.Path.Points
        where stop.Points.Contains(point.Id)
        let missing = MissingStay(path.Path, stop, point)
        let change = new PathPointChange(point.LacksFacing && !IsTurnedByAnother(path, stop) ? stop.Stop.Facing : null, missing > 0 ? point.WaitMs + missing : null)
        where change != default
        select writer.ChangePoint(path.Path, point.Id, change);

    /// <summary>The path has several points on the spot, and one of them turns the creature.</summary>
    private static bool IsTurnedByAnother(PathWithStops path, StopOnPath stop) => path.Path.Points.Any(p => p.HasFacing && stop.Points.Contains(p.Id));

    /// <summary>The creature would walk on before it did everything.</summary>
    private static bool IsTooShort(SpawnPathPoint point, PathStop stop) => stop.LastStepMs > point.WaitMs;

    /// <summary>What the point has to wait longer, so that the creature can do everything in its visit. All points of a visit wait one after another.</summary>
    private static uint MissingStay(SpawnPath path, StopOnPath stop, SpawnPathPoint point)
    {
        if (stop.Visits.Where(v => v.First == point.Id).ToList() is not [var visit])
            return 0;
        var waits = path.Points.Where(p => visit.Points.Contains(p.Id)).Sum(p => p.WaitMs);
        return stop.Stop.LastStepMs > waits ? (uint)(NeededStay(stop.Stop) - waits) : 0;
    }

    private static long NeededStay(PathStop stop) => Math.Max(TimeRounding.Nearest(stop.StayMs), stop.LastStepMs);

    private static IEnumerable<string> TooShortStays(IEnumerable<PathWithStops> walked) =>
        from path in walked
        from stop in path.Stops
        from point in path.Path.Points
        let missing = MissingStay(path.Path, stop, point)
        where missing > 0
        select $"Point {point.Id} of the path {path.Path.Id}: it waits {((long)point.WaitMs).Seconds()} there in the database, but what it does takes {stop.Stop.LastStepMs.Seconds()}. " +
               $"The draft gives the point {((long)(point.WaitMs + missing)).Seconds()} like in the sniff";

    /// <returns>only the stops at points without a script, where the path lacks something</returns>
    internal static List<StopOnPath> OnPath(SpawnPath path, IReadOnlyList<PathStop> stops, IReadOnlyList<PathStay> stays)
    {
        var result = new List<StopOnPath>();
        foreach (var stop in stops)
            if (path.PointsAt(stop.Position) is { Count: > 0 } points && points.All(p => !p.HasScript)
                && (stop.Steps.Count > 0 || points.Any(p => p.LacksFacing) && !points.Any(p => p.HasFacing)) && !result.Exists(other => other.Points.Contains(points[0].Id)))
                result.Add(StopOnPath.Of(path, points, stop.ForScript(WaitAt(points))));
        return result;

        // (what it does until it goes on needs the stay which the point will have)
        uint WaitAt(IReadOnlyList<SpawnPathPoint> points) => points is [var only] && stays.FirstOrDefault(s => path.PointsAt(s.Position).Contains(only))?.WaitInsteadOf(only.WaitMs) is { } wait ? wait : points.Min(p => p.WaitMs);
    }
}
