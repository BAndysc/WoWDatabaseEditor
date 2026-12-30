using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Stories;

/// <summary>A suggestion to script everybody who takes part in a step of a quest at once: who walks, speaks and casts.</summary>
/// <param name="Candidate">the suggestion</param>
/// <param name="Replaces">the ones which are only a part of it</param>
internal sealed record WholeScene(SniffCandidate Candidate, IReadOnlySet<SniffCandidate> Replaces)
{
    /// <summary>More of them are a battle, which nobody writes as one scene.</summary>
    private const int MaxActors = SniffCandidate.MaxGuids;

    /// <param name="sniff">which one it is</param>
    /// <param name="events">of the sniff</param>
    /// <param name="objects">of the sniff</param>
    /// <param name="fights">of the sniff: what the actors do in them is no part of the scene</param>
    /// <param name="scene">of a quest</param>
    /// <param name="title">what the player does</param>
    /// <param name="parts">the suggestions which are there for it</param>
    /// <param name="database">of the actors</param>
    /// <returns>null = nothing is played, or one suggestion has all of it already</returns>
    public static WholeScene? Of(int sniff, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects, FightTimes fights, QuestScene scene, string title,
        IReadOnlyList<SniffCandidate> parts, IStoryDatabase database)
    {
        var actors = scene.FirstActors.Where(guid => objects.GetValueOrDefault(guid) is { IsCreature: true }).ToList();
        if (actors.Count is 0 or > MaxActors)
            return null;
        // (what was before the player did it is no part of the answer)
        var (from, to) = (scene.Trigger.Packet, scene.Ranges[0].To);
        // (who gives up in a fight does it when it is beaten: that starts a script of its own)
        foreach (var part in parts)
            if (part.Scene is { } known && known.FromPacket > from && known.FromPacket <= to && IsOfFight(known))
                to = known.FromPacket - 1;
        var acting = new HashSet<string>();
        var (isPlayed, isNew) = (false, false);
        var lines = new List<string>();
        string? firstLine = null;
        var lastOutsideOfFights = new Dictionary<string, int>();
        var (fighters, gesturing) = (new HashSet<string>(), new HashSet<string>());
        for (int i = events.FirstOfPacket(from); i < events.Count && events[i].Packet <= to; ++i)
            if (events[i] is { Guid: { } guid } e && actors.Contains(guid))
            {
                if (fights.Has(guid, e.TimeMs))
                {
                    fighters.Add(guid);
                    continue;
                }
                lastOutsideOfFights[guid] = e.Packet;
                isPlayed |= e.Type == SniffEventType.Chat || StoryFacts.IsLongMove(e);
                if (e is { Type: SniffEventType.Chat, Text: { } line })
                {
                    isNew |= !database.IsScripted(new LineOfCreature(e.Entry ?? 0, line));
                    firstLine ??= line;
                    lines.Add($"{TimeSpan.FromMilliseconds(e.TimeMs - scene.Trigger.TimeMs):m\\:ss}  {database.Object(objects[guid].Entry, false)}: {line}");
                }
                if (e.Type is SniffEventType.Chat or SniffEventType.Move or SniffEventType.SpellCast or SniffEventType.SpellCastStart)
                    acting.Add(guid);
                else if (e.Type == SniffEventType.Emote)
                    gesturing.Add(guid);
            }
        if (!isPlayed)
            return null;
        // (enemies talk with their hands until the player comes)
        acting.UnionWith(gesturing.Except(fighters));
        // (who does nothing but fight has a script for its fights)
        actors = [.. actors.Where(acting.Contains), .. actors.Where(guid => !acting.Contains(guid) && !fighters.Contains(guid) && guid != scene.Trigger.Guid)];
        if (fighters.Count > 0)
            to = actors.Max(guid => lastOutsideOfFights.GetValueOrDefault(guid, from));
        var scenes = parts.Where(p => p.Scene is { } known && known.FromPacket <= to && known.ToPacket >= from && !IsOfFight(known)).ToList();
        if (scenes is [{ Scene: { } only }] && acting.IsSubsetOf(only.Actors))
            return null;

        // (e.g. only one who walks away: that is a scene when the database has no script of the creature)
        if (!isNew && scenes.Count == 0 && !parts.Any(p => p.Kind == CoverageExtractor.CoverageKind))
            return null;

        var entries = actors.Select(guid => objects[guid].Entry).ToHashSet();
        var who = string.Join(", ", entries.Take(ShownItems.InTitle).Select(entry => database.Object(entry, false)));
        var isOne = entries.Count == 1;
        var candidate = new SniffCandidate
        {
            Id = $"story:{scene.Quest}:{scene.Step}:{scene.Trigger.Packet}", Kind = SceneExtractor.KindName, Subject = isOne ? who : "The whole scene", Quest = scene.Quest, Confidence = ExtractionConfidence.Medium,
            Title = isOne ? $"{who}: {(firstLine == null ? "goes on its way" : $"{lines.Count} {(lines.Count == 1 ? "line" : "lines")}, \"{SceneText.Shorten(firstLine)}\"")}"
                : $"The whole scene: {actors.Count} actors, {who}{(entries.Count > ShownItems.InTitle ? "..." : "")}",
            SniffGuids = actors, Packets = [from, to], Scene = new SniffSceneRange(sniff, from, to, actors),
            Summary = [.. StoryFacts.Of(events, objects, scene, database, hasLines: false), .. lines],
            Notes = [$"What starts it: {title}"]
        };
        return new WholeScene(candidate, parts.Where(p => scenes.Contains(p) || p.Kind == CoverageExtractor.CoverageKind && p.Entry is { } entry && entries.Contains(entry)).ToHashSet());

        bool IsOfFight(SniffSceneRange known) => events.TimeOfPacket(known.FromPacket) is { } start && known.Actors.Any(guid => fights.Has(guid, start));
    }
}
