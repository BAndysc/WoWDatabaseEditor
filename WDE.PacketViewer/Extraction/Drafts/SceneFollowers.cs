using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The companions of the player, which walk behind it wherever it goes.</summary>
public static class SceneFollowers
{
    /// <summary>It, or another one of its entry, walks around outside of the scene as well.</summary>
    private const int MinOtherMoves = 10;

    /// <summary>In yards: so close it stays to the player, who goes at least so far in the meantime. (the client tells the place of the player only now and then)</summary>
    private const float CloseYards = 25, WayYards = 25;

    /// <param name="steps">of the scene, without these moves and turns afterwards</param>
    /// <param name="events">of the sniff</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="player">where the player was. null = nobody knows</param>
    public static IReadOnlyList<LeftOutSteps> RemoveMoves(List<SceneStep> steps, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects, int fromPacket, int toPacket,
        PlayerTrack? player = null)
    {
        var companions = steps.Where(s => s is { Kind: SceneStepKind.Move, Actor: not null } && objects.GetValueOrDefault(s.Actor) is { SummonedByPlayer: true })
            .Select(s => s.Entry).Distinct().ToDictionary(e => e, _ => 0);
        if (companions.Count == 0)
            return [];
        foreach (var e in events)
            if ((e.Packet < fromPacket || e.Packet > toPacket) && e is { Type: SniffEventType.Move or SniffEventType.Teleported, Entry: { } entry } && companions.TryGetValue(entry, out var moves))
                companions[entry] = moves + 1;
        var behind = player == null ? [] : MovesBehind(steps.Where(s => s.Kind == SceneStepKind.Move && companions.ContainsKey(s.Entry)).Select(s => events.First(e => e.Packet == s.Packet && e.Guid == s.Actor)), player);
        return LeftOutSteps.Remove(steps, s => s is { Kind: SceneStepKind.Move or SceneStepKind.Turn or SceneStepKind.Teleport, TargetsPlayer: false }
            && (companions.GetValueOrDefault(s.Entry) >= MinOtherMoves || s.Kind == SceneStepKind.Move && behind.Contains(s.Packet)),
            "it follows the player: a companion does that on its own, any other creature needs a script which lets it follow");
    }

    /// <summary>Who follows is where the player was so long ago, a guide is where the player will be.</summary>
    private const int LagMs = 1500;
    private const int Looks = 4;

    /// <summary>The next part of the same way begins that soon.</summary>
    private const int GoesOnMs = 2000;

    /// <returns>the packets of the ones which follow the player, with the last part of each way: the player can have landed or got away then</returns>
    private static HashSet<int> MovesBehind(IEnumerable<SniffEvent> moves, PlayerTrack player)
    {
        var behind = new HashSet<int>();
        var ends = new Dictionary<string, long>();
        foreach (var move in moves)
            if (IsBehind(move, player) || ends.TryGetValue(move.Guid!, out var end) && move.TimeMs - end <= GoesOnMs && move.Orientation == null)
            {
                behind.Add(move.Packet);
                ends[move.Guid!] = move.TimeMs + (move.DurationMs ?? 0);
            }
        return behind;
    }

    /// <summary>The player goes the same way at the same time, and is ahead.</summary>
    private static bool IsBehind(SniffEvent move, PlayerTrack player)
    {
        // (who follows gets a new order again and again, but a way of its own at once)
        if (ActorWay.Of(move) is not { } way || move is not { DurationMs: > 0, Waits.Count: > 0 })
            return false;
        var (start, duration) = (move.TimeMs, move.DurationMs.Value);
        if (player.PlaceAt(start - LagMs) is not { } from || from.DistanceTo(player.PlaceAt(start + duration)!.Value) < WayYards)
            return false;
        float behind = 0, ahead = 0;
        for (int i = 1; i <= Looks; ++i)
        {
            var time = start + duration * i / Looks;
            var place = way.PlaceAt(time);
            if (place.DistanceTo(player.PlaceAt(time)!.Value) > CloseYards)
                return false;
            behind += place.DistanceTo(player.PlaceAt(time - LagMs)!.Value);
            ahead += place.DistanceTo(player.PlaceAt(time + LagMs)!.Value);
        }
        return behind < ahead;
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
