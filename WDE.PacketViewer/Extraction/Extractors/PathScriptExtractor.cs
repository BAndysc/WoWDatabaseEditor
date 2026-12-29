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

    public PathScriptExtractor(ICachedDatabaseProvider database, IDbcSpellService spells, IEnumerable<ICreaturePathAttachmentProvider> attachments,
        IEnumerable<ISniffScriptDraftWriter> writers, SpawnFormationsLoader formations)
    {
        this.formations = formations;
        this.database = database;
        this.spells = spells;
        paths = new SpawnPaths(database, attachments.ToList());
        writer = writers.FirstOrDefault();
    }

    public string Kind => KindName;
    public string Description => "What patrolling creatures do each time at the stops of their paths (lines, emotes, spells, turns), as scripts of the points";

    /// <summary>What was seen at a stop, for the reader of the suggestion.</summary>
    public sealed record SeenStop(uint Spawn, IReadOnlyList<uint> Points, int Visits, IReadOnlyList<SeenStep> Steps, float? Facing);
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
            foreach (var spawn in ofEntry.GroupBy(c => c.DatabaseCreature!.Guid))
                if (reader.Read([.. spawn]) is { Count: > 0 } stops && await paths.Of(spawn.First().DatabaseCreature!, walkTogether) is { } path && OnPath(path, stops) is { Count: > 0 } onPath)
                    walked.Add(new PathWithStops(path, onPath, spawn.Key));
            if (walked.Count == 0)
                continue;
            var notes = new List<string>();
            List<SniffScriptDraft> drafts = [.. await writer.AtStops(ofEntry.Key, walked, notes), .. PointChanges(writer, walked)];
            if (drafts.Count == 0)
                continue;
            if (database.GetCachedCreatureTemplate(ofEntry.Key) is { } template && drafts.Any(d => d.Tool == ScriptTools.SmartScriptUpdate) && context.ScriptsOf(template) is { } existing)
                notes.Add($"The creature acts by a script already ({existing}): {SniffCandidate.MergeHint}");
            notes.AddRange(TooShortStays(walked));
            var all = walked.SelectMany(w => w.Stops).ToList();
            result.Add(new SniffCandidate
            {
                Id = $"{KindName}:{ofEntry.Key}", Kind = Kind, Entry = ofEntry.Key, Notes = notes, Drafts = drafts,
                SniffGuids = [.. ofEntry.Select(c => c.GuidString).Take(SniffCandidate.MaxGuids)],
                Packets = [.. all.SelectMany(s => s.Stop.Packets).Select(p => p.Packet.Number).Order().Take(SniffCandidate.MaxPackets)],
                Confidence = all.All(s => s.Stop.Visits >= ManyVisits) ? ExtractionConfidence.High : ExtractionConfidence.Medium,
                Title = $"{ofEntry.First().Name ?? "creature"} ({ofEntry.Key}): {(all.Exists(s => s.Stop.Steps.Count > 0) ? "does something" : "looks to one side")} at {all.Count} {(all.Count == 1 ? "stop" : "stops")} of its {(walked.Count == 1 ? "path" : "paths")}",
                Details = walked.SelectMany(w => w.Stops.Select(s => new SeenStop(w.Spawn, s.Points, s.Stop.Visits,
                    [.. s.Stop.Steps.Select(step => new SeenStep(step.Time, step.Kind, step.Id, [.. step.Texts]))], s.Stop.Facing))).ToList()
            });
        }
    }

    private static IEnumerable<SniffScriptDraft> PointChanges(ISniffScriptDraftWriter writer, IEnumerable<PathWithStops> walked) =>
        from path in walked
        from stop in path.Stops
        from point in path.Path.Points
        where stop.Points.Contains(point.Id)
        let change = new PathPointChange(point.LacksFacing && !IsTurnedByAnother(path, stop) ? stop.Stop.Facing : null, IsTooShort(point, stop.Stop) ? (uint)NeededStay(stop.Stop) : null)
        where change != default
        select writer.ChangePoint(path.Path, point.Id, change);

    /// <summary>The path has several points on the spot, and one of them turns the creature.</summary>
    private static bool IsTurnedByAnother(PathWithStops path, StopOnPath stop) => path.Path.Points.Any(p => p.HasFacing && stop.Points.Contains(p.Id));

    /// <summary>The creature would walk on before it did everything.</summary>
    private static bool IsTooShort(SpawnPathPoint point, PathStop stop) => stop.LastStepMs > point.WaitMs;

    private static long NeededStay(PathStop stop) => Math.Max(TimeRounding.Nearest(stop.StayMs), stop.LastStepMs);

    private static IEnumerable<string> TooShortStays(IEnumerable<PathWithStops> walked) =>
        from path in walked
        from stop in path.Stops
        from point in path.Path.Points
        where stop.Points.Contains(point.Id) && IsTooShort(point, stop.Stop)
        select $"Point {point.Id} of the path {path.Path.Id}: it waits {((long)point.WaitMs).Seconds()} there in the database, but what it does takes {stop.Stop.LastStepMs.Seconds()}. " +
               $"The draft gives the point {NeededStay(stop.Stop).Seconds()} like in the sniff";

    /// <returns>only the stops at points without a script, where the path lacks something</returns>
    private static List<StopOnPath> OnPath(SpawnPath path, IReadOnlyList<PathStop> stops)
    {
        var result = new List<StopOnPath>();
        foreach (var stop in stops)
            if (path.PointsAt(stop.Position) is { Count: > 0 } points && points.All(p => !p.HasScript)
                && (stop.Steps.Count > 0 || points.Any(p => p.LacksFacing) && !points.Any(p => p.HasFacing)) && !result.Exists(other => other.Points.Contains(points[0].Id)))
                result.Add(new StopOnPath([.. points.Select(p => p.Id)], stop.ForScript(points.Min(p => p.WaitMs))));
        return result;
    }
}
