using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Stories;

namespace WDE.PacketViewer.Mcp.SniffEvents;

public sealed class SniffStoriesInput
{
    [Description("The 'index' of the open sniffs in packet_documents, a list")]
    public required List<int> DocumentIndexes { get; init; }
    [Description("Only the story of this quest")]
    public uint? Quest { get; init; }
    [Description("Quest, Scene (without a quest), Creature or World. Omitted = quests and scenes")]
    public StoryKind? Kind { get; init; }
    [Description("Low, Medium or High (default Medium)")]
    public ExtractionConfidence MinConfidence { get; init; } = ExtractionConfidence.Medium;
    [Description("Also what the database has already")]
    public bool IncludeExisting { get; init; }
    public int Offset { get; init; }
    [Description("Max stories to return (default 20)")]
    public int Limit { get; init; } = 20;
}

/// <summary>A candidate: the id is the one which sniff_apply_candidates and sniff_extract_candidates know.</summary>
public sealed record StoryPartDto(string Id, string Title, ExtractionConfidence Confidence, bool CanApply, string? Why)
{
    [Description("Of a scene: what sniff_scene_draft takes")]
    public StorySceneDto? Scene { get; init; }
}

public sealed record StorySceneDto(int DocumentIndex, int FromPacket, int ToPacket, IReadOnlyList<string> Actors);

public sealed class StoryChapterDto
{
    public required string Title { get; init; }
    [Description("Where it begins")]
    public SniffPacketPlace? PacketIn { get; init; }
    [Description("What was seen, also what no candidate has")]
    public IReadOnlyList<string>? Facts { get; init; }
    public IReadOnlyList<StoryPartDto>? Candidates { get; init; }
}

public sealed record StoryDto(StoryKind Kind, string Name, IReadOnlyList<StoryChapterDto> Chapters);

public sealed record SniffStoriesOutput(int Total, IReadOnlyList<StoryDto> Stories);

[AutoRegister]
[SingleInstance]
public class SniffStoriesTool(IDocumentManager documentManager, SniffEventIndexService index, Lazy<SniffExtractionService> service, Lazy<SniffStories> stories) : McpTool<SniffStoriesInput, SniffStoriesOutput>
{
    public override string Name => "sniff_stories";
    public override string Description => "Sorts the candidates of sniff_extract_candidates into what belongs together: for each quest what happens when the player accepts it, does it and turns it in " +
        "(who appears, what the player gets on, how long somebody walks, the lines) with the candidates which it needs, then the scenes without a quest. Begin here to script a quest: " +
        "apply its candidates, and give the scene of a chapter to sniff_scene_draft for the scripts (ids with 'story:' are only such scenes).";

    protected override async Task<SniffStoriesOutput> Execute(SniffStoriesInput input, CancellationToken token)
    {
        var documents = input.DocumentIndexes.Distinct().ToList();
        var sniffs = await SniffCandidateHelpers.Load(documentManager, index, documents, token);
        var candidates = await SniffCandidateHelpers.Extract(sniffs, service.Value, null, null, input.IncludeExisting, token);
        candidates.RemoveAll(c => c.Confidence < input.MinConfidence);
        var found = (await stories.Value.Build(sniffs, candidates, token)).Where(s => input.Quest is { } quest ? s.Quest == quest
            : input.Kind is { } kind ? s.Kind == kind : s.Kind is StoryKind.Quest or StoryKind.Scene).ToList();
        return new SniffStoriesOutput(found.Count, [.. found.Skip(input.Offset).Take(input.Limit).Select(s => new StoryDto(s.Kind, s.Name, [.. s.Chapters.Select(c => new StoryChapterDto
        {
            Title = c.Title, Facts = c.Facts.Count > 0 ? c.Facts : null,
            PacketIn = c.At is { Sniff: { } sniff } at ? new SniffPacketPlace { DocumentIndex = documents[sniff], Packet = at.Packet } : null,
            Candidates = c.Parts.Count > 0 ? [.. c.Parts.Select(p => new StoryPartDto(p.Candidate.Id, p.Candidate.Title, p.Candidate.Confidence, p.Candidate.CreateQuery != null, p.Why.Length > 0 ? p.Why : null)
            {
                Scene = p.Candidate.Scene is { } scene ? new StorySceneDto(documents[scene.Sniff], scene.FromPacket, scene.ToPacket, scene.Actors) : null
            })] : null
        })]))]);
    }
}
