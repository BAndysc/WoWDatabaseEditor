using System.Collections.Generic;
using System.Text.Json.Serialization;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>What the reader of a draft has to do next.</summary>
[JsonConverter(typeof(SceneDraftStateConverter))]
public enum SceneDraftState
{
    /// <summary>See the reason.</summary>
    DoNotApply,
    /// <summary>The editor finds something wrong in it.</summary>
    FixProblems,
    /// <summary>It lacks something, or it is not sure how it is built.</summary>
    AnswerQuestions,
    /// <summary>Nothing speaks against it.</summary>
    ReadyForReview
}

internal sealed class SceneDraftStateConverter() : JsonStringEnumConverter<SceneDraftState>(System.Text.Json.JsonNamingPolicy.SnakeCaseLower);

internal static class SceneDraftStates
{
    /// <param name="doNotApply">the reason, null = none</param>
    /// <param name="problems">of the script editor</param>
    /// <param name="questions">which nobody has answered</param>
    public static SceneDraftState Of(string? doNotApply, IReadOnlyCollection<DraftProblem> problems, IReadOnlyCollection<string> questions) =>
        doNotApply != null ? SceneDraftState.DoNotApply : problems.Count > 0 ? SceneDraftState.FixProblems : questions.Count > 0 ? SceneDraftState.AnswerQuestions : SceneDraftState.ReadyForReview;
}
