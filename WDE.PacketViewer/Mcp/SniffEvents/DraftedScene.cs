using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;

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
    /// <summary>Most creatures of the main entry don't play it: none of their own events can start it.</summary>
    public bool StartsWithSignal { get; set; }

    /// <summary>It gets an event of its own. null = there is none</summary>
    public EarlierAnswer? Earlier { get; set; }
    /// <summary>The main actor brings the one whose death starts the scene, null = it is there without that.</summary>
    public SpawnSummon? Summons { get; set; }
    /// <summary>How many events of the database are before the new ones in the drafts. By the names of their scripts</summary>
    public Dictionary<string, int> Kept { get; } = [];
    /// <summary>The draft has the event, and the creature does not have it yet.</summary>
    public bool IsNew(ScriptRow row) => Kept.TryGetValue(row.Script, out var kept) && row.Row >= kept;
    /// <summary>The player takes or finishes them during the scene, but no actor has them.</summary>
    public IReadOnlySet<uint> QuestsOfOthers { get; set; } = new HashSet<uint>();
    public string MainActor => Content.Actors[0];
    public uint MainEntry => Content.MainEntry;
    public IReadOnlySet<string> Actors { get; } = Content.Actors.ToHashSet();
    /// <summary>In the time of the sniff.</summary>
    public long StartMs => Content.StartMs;
    /// <summary>Something happens to the player: a timer can't start it.</summary>
    public bool NeedsPlayer => Steps.Any(s => s is { Kind: SceneStepKind.Cast or SceneStepKind.PlayerCast, TargetsPlayer: true } or { Kind: SceneStepKind.KillCredit or SceneStepKind.CompleteQuest });
}
