using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.Common.Managers;
using WDE.Common.Services.Mcp;
using WDE.Module.Attributes;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Extraction.Stories;
using WDE.PacketViewer.ViewModels;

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

public sealed record StorySceneDto(int DocumentIndex, int FromPacket, int ToPacket, IReadOnlyList<string> Actors)
{
    /// <param name="candidate">the suggestion</param>
    /// <param name="documents">the indexes of the compared documents</param>
    /// <returns>null = it is no scene</returns>
    internal static StorySceneDto? Of(SniffCandidate candidate, IReadOnlyList<int> documents) =>
        candidate.Scene is { } scene ? Of(scene, documents) : null;

    /// <param name="scene">in the compared documents</param>
    /// <param name="documents">the indexes of them</param>
    internal static StorySceneDto Of(SniffSceneRange scene, IReadOnlyList<int> documents) => new(documents[scene.Sniff], scene.FromPacket, scene.ToPacket, scene.Actors);
}

public sealed class StoryChapterDto
{
    public required string Title { get; init; }
    [Description("Where it begins")]
    public SniffPacketPlace? PacketIn { get; init; }
    [Description("What was seen, also what no candidate has")]
    public IReadOnlyList<string>? Facts { get; init; }
    [Description("The ones for the scene first, then spawns, looks and loot of who takes part")]
    public IReadOnlyList<StoryPartDto>? Candidates { get; init; }
    [Description("With includeExisting: the ids of candidates which change nothing, the database has it already")]
    public IReadOnlyList<string>? AsInDatabase { get; init; }
}

public sealed record StoryDto(StoryKind Kind, string Name, IReadOnlyList<StoryChapterDto> Chapters);

/// <summary>A step of a quest for which the database has scripts already.</summary>
public sealed record KnownStepDto(string Title, IReadOnlyList<string> Facts, StorySceneDto Scene);

public sealed record KnownQuestDto(string Name, IReadOnlyList<KnownStepDto> Steps);

public sealed record SniffStoriesOutput(int Total, IReadOnlyList<StoryDto> Stories)
{
    [Description("Quests where something was seen, but there is no candidate: the database has scripts of these creatures. Whether they do the same was NOT compared. " +
        "Give the scene to sniff_verify_scene before you call it done")]
    public IReadOnlyList<KnownQuestDto>? HaveScripts { get; init; }
    [Description("Why there is no story of the quest, or what it needs first")]
    public string? Note { get; init; }
}

[AutoRegister]
[SingleInstance]
public class SniffStoriesTool(IDocumentManager documentManager, SniffEventIndexService index, Lazy<SniffExtractionService> service, Lazy<SniffStories> stories, ICachedDatabaseProvider database) : McpTool<SniffStoriesInput, SniffStoriesOutput>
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
        var news = input.IncludeExisting ? (await SniffCandidateHelpers.Extract(sniffs, service.Value, null, null, false, token)).Select(c => c.Id).ToHashSet() : null;
        bool IsKnown(StoryPart part) => news != null && part.Candidate.Scene == null && !news.Contains(part.Candidate.Id);
        bool IsWanted(SniffStory s) => input.Quest is { } quest ? s.Quest == quest
            : input.Kind is { } kind ? s.Kind == kind : s.Kind is StoryKind.Quest or StoryKind.Scene;
        var sorted = await stories.Value.Build(sniffs, candidates, token);
        var found = sorted.Stories.Where(IsWanted).ToList();
        var known = input.Offset > 0 ? [] : sorted.Known.Where(IsWanted).Select(s => new KnownQuestDto(s.Name, [.. s.Chapters.Select(c => new KnownStepDto(c.Title, c.Facts, StorySceneDto.Of(c.Seen!, documents)))])).ToList();
        return new SniffStoriesOutput(found.Count, [.. found.Skip(input.Offset).Take(input.Limit).Select(s => new StoryDto(s.Kind, s.Name, [.. s.Chapters.Select(c => new StoryChapterDto
        {
            Title = c.Title, Facts = c.Facts.Count > 0 ? c.Facts : null,
            PacketIn = c.At is { Sniff: { } sniff } at ? new SniffPacketPlace { DocumentIndex = documents[sniff], Packet = at.Packet } : null,
            AsInDatabase = c.Parts.Where(IsKnown).Select(p => p.Candidate.Id).ToList() is { Count: > 0 } known ? known : null,
            Candidates = c.Parts.Where(p => !IsKnown(p)).OrderBy(p => SniffSuggestionCategory.IsOfWorld(p.Candidate.Kind)).ToList() is { Count: > 0 } parts ? [.. parts.Select(p => new StoryPartDto(p.Candidate.Id, p.Candidate.Title, p.Candidate.Confidence, p.Candidate.CreateQuery != null, p.Why.Length > 0 ? p.Why : null)
            {
                Scene = StorySceneDto.Of(p.Candidate, documents)
            })] : null
        })]))])
        {
            HaveScripts = known.Count > 0 ? known : null,
            Note = input.Quest is { } wanted ? NoteOf(wanted, await database.GetQuestTemplate(wanted) != null, found.Count + known.Count > 0, input.IncludeExisting) : null
        };
    }

    internal static string? NoteOf(uint quest, bool isInDatabase, bool hasStory, bool includesExisting) =>
        !isInDatabase ? $"The database has no quest {quest}, it can be of a newer client: its template comes first. sniff_quest_summary shows what the player did"
        : hasStory ? null
        : includesExisting ? $"The sniff has nothing of the quest {quest}, or only guesses (minConfidence): see sniff_quest_summary"
        : $"Nothing of the quest {quest} is new: the sniff has nothing of it, or the database has all of it already (includeExisting shows that)";
}
