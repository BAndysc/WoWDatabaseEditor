using System.Collections.Generic;
using System.ComponentModel;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Mcp.SniffEvents;

public class SniffSceneDraftInput
{
    [Description("Index of the packet viewer document (packet_documents)")]
    public required int DocumentIndex { get; init; }
    [Description("First packet of the scene")]
    public required int FromPacket { get; init; }
    [Description("Last packet of the scene")]
    public required int ToPacket { get; init; }
    [Description("The actors: full guids of sniff_objects, their last hex digits, the short form of the compact lines (27741#3D397F), or the entry when only one creature of it acts in these packets. Take one guid per actor. The first one is the main actor")]
    public required List<string> Actors { get; init; }
    [Description("The 'index' of other open sniffs with the same scene: lines which the player of this sniff did not hear are taken from them")]
    public List<int>? OtherDocumentIndexes { get; init; }
    [Description("Leave out steps of these kinds")]
    public List<SceneStepKind>? Skip { get; init; }
    [Description("Keep what the actors cast in their fights. By default the draft leaves it out: the script of the fights does it, with timers")]
    public bool WithFightCasts { get; init; }
    [Description("The drafts as if no scripts were there: without the events which the creatures have in the database, and the verification tells only about the drafts. Don't apply such drafts, they would remove these events")]
    public bool IgnoreExisting { get; init; }
    [Description("Write the drafts also when 'doNotApply' tells that they must not be applied. By default they are left out then")]
    public bool DraftsAnyway { get; init; }

    /// <summary>The same scene with other actors, or in another order.</summary>
    internal SniffSceneDraftInput With(List<string> actors) => new()
    {
        DocumentIndex = DocumentIndex, FromPacket = FromPacket, ToPacket = ToPacket, Actors = actors, OtherDocumentIndexes = OtherDocumentIndexes, Skip = Skip, IgnoreExisting = IgnoreExisting, WithFightCasts = WithFightCasts, DraftsAnyway = DraftsAnyway
    };
}

/// <summary>A script which does a part of the scene already.</summary>
public sealed class ExistingSceneScript
{
    public required string Script { get; init; }
    [Description("How many of the steps of the timeline it does")]
    public required int Steps { get; init; }
    [Description("Like in sniff_verify_scene, in percent: a step at another time counts as wrong")]
    public required int? Score { get; init; }
    [Description("What the script does at another time or in another way than in the sniff, in ms from the start of the scene. Omitted = nothing")]
    public IReadOnlyList<string>? Differences { get; init; }
    [Description("What happened in the sniff and the script does not do, in ms from the start of the scene")]
    public required IReadOnlyList<MissingSceneStep> Missing { get; init; }
    [Description("Its timed lists or dbscripts with the waits of the sniff. Omitted = no wait is wrong")]
    public CorrectedWaits? CorrectedWaits { get; init; }
}

public sealed class SniffSceneDraftOutput
{
    [Description("Read this before the score: can the drafts be used? 'answer_questions' = as they are the scene does not work or not always, no matter how high the score is, see openQuestions. " +
                 "'ready_for_review' = nothing is known which speaks against them, the notes tell what to check")]
    public required SceneDraftState State { get; init; }
    [Description("Why the drafts must not be applied as they are: a script plays the scene already, with the drafts it would run twice. The answer has no drafts then, see draftsAnyway. Omitted = no such script was found")]
    public string? DoNotApply { get; init; }
    [Description("The draft is not ready before these are answered: what starts it is not known, a target is not clear, or the sniff speaks against the way in which it is built. The score does not know them. Omitted = none")]
    public IReadOnlyList<string>? OpenQuestions { get; init; }
    [Description("The script of the editor which is the most like this scene: when it does most of the steps change it, don't add the draft. Omitted = there is none")]
    public ExistingSceneScript? Existing { get; init; }
    [Description("The lines come in another order every time: the groups of lines of which one is said at a time, what comes with each and what the player does then, the rounds and the endings, " +
                 "of all plays in the sniff. Write the script from this and not from the drafts, they repeat one play. Omitted = the order is always the same")]
    public RandomOrder? RandomOrder { get; init; }
    [Description("What happens, with milliseconds from the start of the scene")]
    public required List<string> Timeline { get; init; }
    [Description("Inputs for the named script tools. They are drafts: set the trigger, check the targets and add safety nets")]
    public required IReadOnlyList<SniffScriptDraft> Drafts { get; init; }
    [Description("The drafts, compared with the scene like sniff_verify_scene does it: only the steps with a problem. A score of 100 only says that the draft plays the timeline again: whether something else belongs to the scene (another actor, " +
                 "what the player does) is told by the open questions, the notes and sniff_events. Verify again after your changes")]
    public SceneVerification? Verification { get; init; }
    [Description("What the script editor finds wrong in the drafts. Omitted = nothing")]
    public IReadOnlyList<DraftProblem>? DraftProblems { get; init; }
    public required List<string> Notes { get; init; }
}
