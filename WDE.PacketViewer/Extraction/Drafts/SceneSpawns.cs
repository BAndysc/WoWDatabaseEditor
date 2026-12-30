using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The creatures of one entry which appear in sight.</summary>
/// <param name="Playing">say a line of the scene</param>
/// <param name="Silent">don't say one</param>
public readonly record struct SceneSpawns(int Playing, int Silent)
{
    private const int ManyTimes = 2;

    /// <summary>The scene is not what every one of them does when it spawns.</summary>
    public bool IsOnlyOfSome => Silent > Playing * ManyTimes;

    /// <returns>none when the entry says nothing in the scene: then nothing tells who plays it</returns>
    public static SceneSpawns Count(IReadOnlyList<SniffEvent> events, uint entry, IReadOnlyList<SceneStep> steps)
    {
        var lines = steps.Where(s => s.Entry == entry).SelectMany(s => s.Texts).ToHashSet();
        if (lines.Count == 0)
            return default;
        var (spawned, playing) = (new HashSet<string>(), new HashSet<string>());
        foreach (var e in events)
            if (e.Entry != entry || e.Guid == null)
                continue;
            else if (e.Type == SniffEventType.Spawn)
                spawned.Add(e.Guid);
            else if (e is { Type: SniffEventType.Chat, Text: { } text } && lines.Contains(text))
                playing.Add(e.Guid);
        spawned.ExceptWith(playing);
        return new SceneSpawns(playing.Count, spawned.Count);
    }
}
