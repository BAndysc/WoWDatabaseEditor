using System;
using System.Collections.Generic;
using System.Numerics;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>Finds the actors which are there again soon after a script despawned them: the usual time of their spawn is for those who were killed.</summary>
public static class SceneRespawns
{
    /// <summary>What comes later can be the usual time.</summary>
    private const int SoonMs = 20_000;
    private const float SamePlaceYards = 2;

    public static string Describe(SceneStep despawn) =>
        $"{despawn.Entry} is there again {despawn.RespawnSeconds} s after its despawn at {despawn.Time} ms: the draft lets it respawn then, the time of its row in the creature table is for the others";

    /// <summary>Tells the despawns when the creature is there again.</summary>
    /// <param name="steps">of the scene</param>
    /// <param name="events">of the sniff</param>
    /// <param name="objects">all of the sniff by the guid</param>
    public static void Mark(IReadOnlyList<SceneStep> steps, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        foreach (var step in steps)
            if (step is { Kind: SceneStepKind.Despawn, Actor: { } actor } && objects.GetValueOrDefault(actor) is { IsSummon: false, FirstPosition: { } home })
                step.RespawnSeconds = FindRespawn(step.Entry, home, step.Packet, events, objects);
    }

    private static int? FindRespawn(uint entry, float[] home, int packet, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        for (int i = events.FirstOfPacket(packet), first = i; i < events.Count && events[i].TimeMs - events[first].TimeMs <= SoonMs; ++i)
            if (events[i] is { Type: SniffEventType.Spawn, Guid: { } guid, Position: { } place } spawn && spawn.Entry == entry && objects.GetValueOrDefault(guid) is { IsSummon: false }
                && Vector3.Distance(new Vector3(place), new Vector3(home)) <= SamePlaceYards)
                return Math.Max(1, (int)MathF.Round((spawn.TimeMs - events[first].TimeMs) / 1000f));
        return null;
    }
}
