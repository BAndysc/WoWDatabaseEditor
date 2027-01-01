using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Verification;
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

    /// <summary>In yards.</summary>
    private const float SamePlace = 5;
    /// <summary>What spawns sooner after another one belongs to it.</summary>
    private const int OwnSpawnMs = 10000;

    /// <summary>The others of the entry which appeared at the same place, when the player had done something else before each of them, or nothing: then a timer brings them, whatever the player does.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="spawn">of the scene, with what the player did before it</param>
    /// <returns>how many, 0 = it can be the reason</returns>
    public static int CountWithoutCause(IReadOnlyList<SniffEvent> events, SceneTrigger spawn)
    {
        if (spawn is not { Before: { } cause, Guid: { } guid } || events.FirstOrDefault(e => e.Type == SniffEventType.Spawn && e.Guid == guid) is not { } own || ScenePosition.Of(own.Position) is not { } place)
            return 0;
        var others = events.Where(e => e.Type == SniffEventType.Spawn && e.Entry == own.Entry && e.Guid != guid && Math.Abs(e.TimeMs - own.TimeMs) >= OwnSpawnMs && ScenePosition.Of(e.Position)?.DistanceTo(place) <= SamePlace).ToList();
        return others.Count >= ManyTimes && others.TrueForAll(e => SceneTrigger.FindBefore(events, e.TimeMs)?.IsSameAs(cause) != true) ? others.Count : 0;
    }
}
