using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The companions of the player, which walk behind it wherever it goes.</summary>
public static class SceneFollowers
{
    /// <summary>It, or another one of its entry, walks around outside of the scene as well.</summary>
    private const int MinOtherMoves = 10;

    /// <param name="steps">of the scene, without these moves and turns afterwards</param>
    /// <param name="events">of the sniff</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    public static IReadOnlyList<LeftOutSteps> RemoveMoves(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects, int fromPacket, int toPacket)
    {
        var companions = steps.Where(s => s is { Kind: SceneStepKind.Move, Actor: not null } && objects.GetValueOrDefault(s.Actor) is { SummonedByPlayer: true })
            .Select(s => s.Entry).Distinct().ToDictionary(e => e, _ => 0);
        if (companions.Count == 0)
            return [];
        foreach (var e in events)
            if ((e.Packet < fromPacket || e.Packet > toPacket) && e is { Type: SniffEventType.Move or SniffEventType.Teleported, Entry: { } entry } && companions.TryGetValue(entry, out var moves))
                companions[entry] = moves + 1;
        return LeftOutSteps.Remove(steps, s => s is { Kind: SceneStepKind.Move or SceneStepKind.Turn or SceneStepKind.Teleport, TargetsPlayer: false }
            && companions.GetValueOrDefault(s.Entry) >= MinOtherMoves, "it follows the player");
    }

    /// <summary>What a companion says depends on where the player is: its lines come once, though it always does the same between them.</summary>
    /// <param name="scene">what the actor does in the scene</param>
    /// <param name="events">of the sniff</param>
    /// <param name="actor">which says it</param>
    public static bool SaysOnce(IReadOnlyList<SniffEvent> scene, IReadOnlyList<SniffEvent> events, SniffObjectInfo actor)
    {
        if (!actor.SummonedByPlayer)
            return false;
        var lines = scene.Where(e => e is { Type: SniffEventType.Chat, Text: not null }).Select(e => e.Text!).ToList();
        return lines.Count > 0 && lines.Distinct().Count() == lines.Count && events.Count(e =>
            e.Type == SniffEventType.Chat && e.Guid == actor.Guid && e.Text != null && lines.Contains(e.Text)) == lines.Count;
    }
}
