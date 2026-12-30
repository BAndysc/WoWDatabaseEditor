using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>A scene on the way to its draft.</summary>
/// <param name="Input">of the tool</param>
/// <param name="Sniff">with the scene</param>
/// <param name="Content">what the actors do</param>
/// <param name="Plays">how often the main actor does it</param>
/// <param name="Notes">for the reader of the draft</param>
internal sealed record DraftedScene(SniffSceneDraftInput Input, SniffEventCollector Sniff, SniffScene Content, IReadOnlyList<SceneBuilder.ScenePlay> Plays, List<string> Notes)
{
    public List<SceneStep> Steps => Content.Steps;
    /// <summary>The script of the editor which does most of it, null = none.</summary>
    public string? AlreadyPlayedBy { get; set; }
    /// <summary>The events of the database which the draft does not keep, as it does the same. By the names of their scripts</summary>
    public HashSet<string> Replaced { get; } = [];
    /// <summary>The player takes or finishes them during the scene, but no actor has them.</summary>
    public IReadOnlySet<uint> QuestsOfOthers { get; set; } = new HashSet<uint>();
    public string MainActor => Content.Actors[0];
    public uint MainEntry => Content.MainEntry;
    public IReadOnlySet<string> Actors { get; } = Content.Actors.ToHashSet();
    /// <summary>In the time of the sniff.</summary>
    public long StartMs => Content.StartMs;
    /// <summary>Something happens to the player: a timer can't start it.</summary>
    public bool NeedsPlayer => Steps.Any(s => s is { Kind: SceneStepKind.Cast, TargetsPlayer: true } or { Kind: SceneStepKind.KillCredit or SceneStepKind.CompleteQuest });
}
