using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction.Formations;
using WDE.PacketViewer.Extraction.Movement;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Creatures which patrol together: one path for all of them, and a place for each around the leader.</summary>
[AutoRegister]
[SingleInstance]
public class FormationExtractor : ISniffCandidateExtractor
{
    public const string KindName = "formation";
    /// <summary>They kept their places so well on such a long way: it is no chance.</summary>
    private const float GoodFit = 0.8f;

    private readonly IFormationWriter? writer;
    private readonly SpawnFormationsLoader formations;
    private readonly SpawnPaths paths;

    public FormationExtractor(ICachedDatabaseProvider database, IEnumerable<ICreaturePathAttachmentProvider> attachments,
        IEnumerable<IFormationWriter> writers, SpawnFormationsLoader formations)
    {
        writer = writers.FirstOrDefault();
        this.formations = formations;
        paths = new SpawnPaths(database, attachments.ToList());
    }

    public string Kind => KindName;
    public string Description => "Creatures which patrol together: a formation with the path of its leader";

    /// <summary>What was seen of a follower, for the reader of the suggestion.</summary>
    public sealed record SeenFollower(uint Spawn, uint Entry, string? Name, float Distance, float Ahead, float Left);

    public async Task Extract(SniffExtractionContext context, List<SniffCandidate> result, CancellationToken token)
    {
        var known = await context.FormationsOf(formations);
        foreach (var seen in context.SeenFormations)
        {
            token.ThrowIfCancellationRequested();
            var inFormation = seen.Spawns.Where(s => known.Of(s) != null).ToList();
            if (inFormation.Count == seen.Group.Followers.Count + 1 && !context.IncludeExisting)
                continue;
            if (await ToCandidate(context, seen, known, inFormation) is { } candidate)
                result.Add(candidate);
        }
    }

    /// <returns>null = it is not known which way they go</returns>
    private async Task<SniffCandidate?> ToCandidate(SniffExtractionContext context, SeenFormation seen, SpawnFormations known, List<uint> inFormation)
    {
        var (group, leader) = (seen.Group, seen.SpawnOf(seen.Group.Leader));
        var hasPath = await paths.Of(leader, known, context.Addons) is { Points.Count: > 1 };
        var path = hasPath ? null : seen.Path;
        if (!hasPath && path == null)
            return null;

        var names = NamesOf(seen);
        var formation = new NewFormation(leader, group.Followers, seen.Spawns.ToDictionary(s => s, seen.SpawnOf), seen.Leader[0].Name, $"{names} - Patrol of {leader.Guid}", path);
        var notes = new List<string>
        {
            $"They walked {group.Yards:0} yd together and were at their places on {group.Fit * 100:0}% of the way",
            path == null ? "The leader keeps its path of the database" : $"Path of the leader: {path.Reason}"
        };
        if (path is { Shape: PatrolShape.Partial })
            notes.Add("The end of the path was not seen: the creatures would walk straight from the last point to the first one");
        if (writer?.NoteOf(formation) is { } note)
            notes.Add(note);
        if (inFormation.Count > 0)
            notes.Add(inFormation.Count == group.Followers.Count + 1 ? "They are in a formation of the database already"
                : $"The spawns {string.Join(", ", inFormation)} are in a formation of the database already: add the others to it");
        if (context.OnlyEntry != null)
            notes.Add("Only spawns of this entry were looked at: others can walk with them, look for all entries");

        var sure = group is { Fit: >= GoodFit, Yards: >= SeenFormation.LongWay } ? ExtractionConfidence.High : ExtractionConfidence.Medium;
        return new SniffCandidate
        {
            Id = $"{KindName}:{leader.Guid}", Kind = Kind, Entry = leader.Entry, DatabaseGuid = leader.Guid, Notes = notes,
            Confidence = path != null && path.Confidence < sure ? path.Confidence : sure,
            SniffGuids = [.. seen.Spawns.Select(s => seen.Units[s][0].GuidString).Take(SniffCandidate.MaxGuids)],
            Packets = [.. seen.Leader.SelectMany(u => u.Tracks).Select(t => t.FirstPacket).Order().Take(SniffCandidate.MaxPackets)],
            Title = $"{names} walk together{(path == null ? "" : $", {path.Length:0} yd path")}",
            Details = group.Followers.Select(f => new SeenFollower(f.Unit, seen.SpawnOf(f.Unit).Entry, seen.Units[f.Unit][0].Name, f.Offset.Yards, f.Offset.Ahead, f.Offset.Left)).ToList(),
            CreateQuery = writer == null || inFormation.Count > 0 ? null : execute => writer.Write(formation, execute),
            Preview = path == null ? null : new SniffPreview.Path(leader.Map, leader.Entry, leader.Guid, false, formation.Name, PatrolPathWriter.Preview(path, leader))
        };
    }

    /// <summary>The names with the entries and how many there are, the leader first.</summary>
    private static string NamesOf(SeenFormation seen) => string.Join(" & ", seen.Spawns.GroupBy(s => seen.SpawnOf(s).Entry)
        .Select(same => $"{seen.Units[same.First()][0].Name} {same.Key}{(same.Count() > 1 ? $" x{same.Count()}" : "")}"));
}
