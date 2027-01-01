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
/// <param name="Replaces">the ones which are only a part of it. (a sure part with its own start stays: it is easier to script than all at once)</param>
internal sealed record WholeScene(SniffCandidate Candidate, IReadOnlySet<SniffCandidate> Replaces)
{
    /// <summary>More of them are a battle, which nobody writes as one scene.</summary>
    private const int MaxActors = SniffCandidate.MaxGuids;

    /// <summary>An answer to what the player does begins sooner.</summary>
    private const int LatestAnswerMs = 5000;
    /// <summary>Said so often at other times, too, nobody needs the player for it.</summary>
    private const int EnoughOtherTimes = 2;

    /// <summary>Somebody near says it now and then, and just then the player did something with somebody else.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="trigger">what the player did</param>
    /// <param name="line">the first one after it</param>
    internal static bool IsSmallTalk(IReadOnlyList<SniffEvent> events, SniffEvent trigger, SniffEvent line) =>
        line.Guid != trigger.Guid && line.Entry != trigger.Entry && line.TimeMs - trigger.TimeMs > LatestAnswerMs &&
        events.Count(e => e.Type == SniffEventType.Chat && e.Guid == line.Guid && e.Text == line.Text && e.Packet != line.Packet) >= EnoughOtherTimes;

    /// <param name="sniff">which one it is</param>
    /// <param name="events">of the sniff</param>
    /// <param name="objects">of the sniff</param>
    /// <param name="fights">of the sniff: what the actors do in them is no part of the scene</param>
    /// <param name="scene">of a quest</param>
    /// <param name="others">of the same quest: who only begins with one of them is no part of this scene</param>
    /// <param name="deeds">what the player does for all quests: an answer to the one of this scene ends before the next one</param>
    /// <param name="title">what the player does</param>
    /// <param name="parts">the suggestions which are there for it</param>
    /// <param name="database">of the actors</param>
    /// <returns>null = nothing is played, or one suggestion has all of it already</returns>
    public static WholeScene? Of(int sniff, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects, FightTimes fights, QuestScene scene, IReadOnlyList<QuestScene> others, IReadOnlyList<SniffEvent> deeds, string title,
        IReadOnlyList<SniffCandidate> parts, IStoryDatabase database)
    {
        var actors = scene.FirstActors.Where(guid => objects.GetValueOrDefault(guid) is { IsCreature: true }).ToList();
        // (what was before the player did it is no part of the answer)
        var (from, to) = (scene.Trigger.Packet, scene.Ranges[0].To);
        // (the actors of the time before are still known when the player does the same once more)
        RemoveIdle(events, actors, from, to);
        RemoveReplaced(events, objects, actors, scene.Trigger);
        var target = scene.Step == QuestStep.Action ? DeedTarget.Of(events, scene.Trigger) : null;
        if (scene.Trigger.Guid == null && target is { } answers && answers.Answers(events) && objects.GetValueOrDefault(answers.Guid) is { IsCreature: true } && !actors.Contains(answers.Guid))
            actors.Insert(0, answers.Guid);
        var nextTarget = target is { } first ? RemoveOfNextTargets(events, actors, scene.Trigger, first, to) : null;
        if (actors.Count is 0 or > MaxActors)
            return null;
        // (who gives up in a fight does it when it is beaten: that starts a script of its own)
        foreach (var part in parts)
            if (part.Scene is { } known && known.FromPacket > from && known.FromPacket <= to && IsOfFight(known))
                to = known.FromPacket - 1;
        var next = scene.Step == QuestStep.Action ? null : NextDeed(events, actors, deeds, from, to);
        if (next != null)
            to = next.Packet - 1;
        var again = PlayedAgain(events, actors, from, to);
        if (again != null)
            to = again.Packet - 1;
        var acting = new HashSet<string>();
        var playing = new HashSet<string>();
        var lines = new List<SniffEvent>();
        var (firstStep, lastOutsideOfFights) = (new Dictionary<string, int>(), new Dictionary<string, int>());
        var (fighters, gesturing) = (new HashSet<string>(), new HashSet<string>());
        for (int i = events.FirstOfPacket(from); i < events.Count && events[i].Packet <= to; ++i)
            if (events[i] is { Guid: { } guid } e && actors.Contains(guid))
            {
                if (IsFighting(guid, e.TimeMs))
                {
                    fighters.Add(guid);
                    continue;
                }
                lastOutsideOfFights[guid] = e.Packet;
                if (SceneBuilder.IsStep(e) && e.Type != SniffEventType.Despawn)
                    firstStep.TryAdd(guid, e.Packet);
                if (e.Type == SniffEventType.Chat || StoryFacts.IsLongMove(e))
                    playing.Add(guid);
                if (e is { Type: SniffEventType.Chat, Text.Length: > 0 })
                    lines.Add(e);
                if (e.Type is SniffEventType.Chat or SniffEventType.Move or SniffEventType.SpellCast or SniffEventType.SpellCastStart)
                    acting.Add(guid);
                else if (e.Type == SniffEventType.Emote)
                    gesturing.Add(guid);
            }
        // (enemies talk with their hands until the player comes)
        acting.UnionWith(gesturing.Except(fighters));
        // the player did the next thing before it was over
        var ofOthers = actors.Where(guid => firstStep.TryGetValue(guid, out var began) && others.Any(o => o.Trigger.Packet > from && o.Trigger.Packet <= began && o.FirstActors.Contains(guid))).ToHashSet();
        var hasLeft = ofOthers.Count > 0 && ofOthers.Count < actors.Count;
        if (hasLeft || next != null)
            actors.RemoveAll(guid => ofOthers.Contains(guid) || !firstStep.ContainsKey(guid));
        // (who does something only since then waits for something else)
        if (nextTarget is { } nextUse)
            actors.RemoveAll(guid => !acting.Contains(guid) || firstStep.GetValueOrDefault(guid, int.MaxValue) > nextUse);
        // (a click starts it for others, too: that it comes again is no sign there)
        if (!actors.Exists(playing.Contains) || scene.Step != QuestStep.Action && lines.Find(e => actors.Contains(e.Guid!)) is { } line && IsSmallTalk(events, scene.Trigger, line))
            return null;
        acting.IntersectWith(actors);
        lines.RemoveAll(e => !actors.Contains(e.Guid!));
        // (a play of it which was seen for longer, up to the end)
        if (acting.All(guid => parts.Any(p => p.Scene?.StartedBySpell is { } spell && p.Entry == objects[guid].Entry && (spell == scene.Trigger.Spell || HitsAtOnce(spell, p.Entry.Value)))))
            return null;
        var isNew = lines.Exists(e => !database.IsScripted(new LineOfCreature(e.Entry ?? 0, e.Text!)));
        // (who does nothing but fight has a script for its fights)
        actors = [.. actors.Where(acting.Contains), .. actors.Where(guid => !acting.Contains(guid) && !fighters.Contains(guid) && guid != scene.Trigger.Guid)];
        if (actors.Count == 0)
            return null;
        if (fighters.Count > 0 || hasLeft || nextTarget != null)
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
            Title = isOne ? $"{who}: {(lines.Count == 0 ? "goes on its way" : $"{lines.Count} {(lines.Count == 1 ? "line" : "lines")}, \"{SceneText.Shorten(lines[0].Text!)}\"")}"
                : $"The whole scene: {actors.Count} actors, {who}{(entries.Count > ShownItems.InTitle ? "..." : "")}",
            SniffGuids = actors, Packets = [from, to], Scene = new SniffSceneRange(sniff, from, to, actors),
            Summary = [.. StoryFacts.Of(events, objects, scene, database, others, hasLines: false),
                .. lines.Select(e => $"{TimeSpan.FromMilliseconds(e.TimeMs - scene.Trigger.TimeMs):m\\:ss}  {database.Object(objects[e.Guid!].Entry, false)}: {e.Text}")],
            Notes = [$"What starts it: {title}", .. again == null ? Array.Empty<string>() : [$"{SceneTrigger.Of(again)!.Description} in packet {again.Packet}, and it is played once more: that has to start the same script"]]
        };
        return new WholeScene(candidate, parts.Where(p => scenes.Contains(p) && (isOne || p.Confidence != ExtractionConfidence.High) || p.Kind == CoverageExtractor.CoverageKind && p.Entry is { } entry && entries.Contains(entry)).ToHashSet());

        // (an object which the player uses can cast it, and the next one of the entry is hit when the player does it again)
        bool HitsAtOnce(uint spell, uint entry)
        {
            for (int i = events.FirstAt(scene.Trigger.TimeMs); i < events.Count && events[i].TimeMs - scene.Trigger.TimeMs <= SceneBuilder.SameMomentMs; ++i)
                if (events[i].Type == SniffEventType.SpellCast && events[i].Spell == spell && acting.Any(guid => objects[guid].Entry == entry && events[i].IsOn(guid)))
                    return true;
            return false;
        }

        bool IsOfFight(SniffSceneRange known) => events.TimeOfPacket(known.FromPacket) is { } start && known.Actors.Any(guid => IsFighting(guid, start));

        // (nobody can click an enemy, but who gave up in a fight can still have the flag of it)
        // (and what the player uses something on, dead or not, answers that)
        bool IsFighting(string guid, long timeMs) => fights.Has(guid, timeMs) && (guid != target?.Guid || !target.Value.IsAnswer(timeMs)) && (guid != scene.Trigger.Guid || timeMs < scene.Trigger.TimeMs || scene.Trigger.Type is not (SniffEventType.PlayerSpellClick or SniffEventType.GossipSelect));
    }

    /// <summary>The player does the same to somebody else before the scene is over: who comes for that one is of another play.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="actors">of the scene</param>
    /// <param name="trigger">what the player did first</param>
    /// <param name="first">to whom</param>
    /// <param name="to">the last packet of the scene</param>
    /// <returns>the packet in which the player goes on with the next one, null = there is no other play</returns>
    private static int? RemoveOfNextTargets(IReadOnlyList<SniffEvent> events, List<string> actors, SniffEvent trigger, DeedTarget first, int to)
    {
        var others = new HashSet<string>();
        int? nextUse = null;
        for (int i = events.FirstOfPacket(trigger.Packet); i < events.Count && events[i].Packet <= to; ++i)
        {
            var e = events[i];
            if (e.TimeMs > first.HitMs && QuestScenes.IsSame(e, trigger) && DeedTarget.Of(events, e) is { } next && next.Guid != first.Guid)
            {
                others.Add(next.Guid);
                nextUse ??= e.Packet;
            }
            else if (others.Count > 0 && e is { Type: SniffEventType.Spawn, Guid: { } comes } && comes != first.Guid)
                others.Add(comes);
        }
        return actors.RemoveAll(others.Contains) > 0 ? nextUse : null;
    }

    /// <summary>So soon the ones of the first time are away.</summary>
    private const int ReplacedMs = 2000;

    /// <summary>The player does it once more, and new creatures come in place of the ones of the first time.</summary>
    private static void RemoveReplaced(IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects, List<string> actors, SniffEvent trigger)
    {
        var (gone, come) = (new HashSet<string>(), new HashSet<uint>());
        for (int i = events.FirstOfPacket(trigger.Packet); i < events.Count && events[i].TimeMs - trigger.TimeMs <= ReplacedMs; ++i)
            if (events[i] is { Guid: { } guid, Type: SniffEventType.Despawn or SniffEventType.Spawn or SniffEventType.InRange } e && actors.Contains(guid))
            {
                if (e.Type == SniffEventType.Despawn)
                    gone.Add(guid);
                else
                    come.Add(objects[guid].Entry);
            }
        actors.RemoveAll(guid => gone.Contains(guid) && come.Contains(objects[guid].Entry));
    }

    /// <summary>Who does nothing in these packets, and nobody does something to it, is no actor.</summary>
    private static void RemoveIdle(IReadOnlyList<SniffEvent> events, List<string> actors, int from, int to)
    {
        var present = new HashSet<string>();
        for (int i = events.FirstOfPacket(from); i < events.Count && events[i].Packet <= to; ++i)
        {
            var e = events[i];
            if (e.Type is SniffEventType.Despawn or SniffEventType.OutOfRange)
                continue;
            if (e.Guid != null)
                present.Add(e.Guid);
            if (e.Target != null)
                present.Add(e.Target);
            if (e.Targets != null)
                present.UnionWith(e.Targets);
        }
        actors.RemoveAll(guid => !present.Contains(guid));
    }

    /// <summary>The player does the next thing for a quest, and nobody who has spoken until then goes on with it.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="actors">of the scene</param>
    /// <param name="deeds">what the player does for the quests, each once</param>
    /// <param name="from">the first packet of the scene</param>
    /// <param name="to">the last one</param>
    private static SniffEvent? NextDeed(IReadOnlyList<SniffEvent> events, IReadOnlyList<string> actors, IReadOnlyList<SniffEvent> deeds, int from, int to)
    {
        var speakers = new HashSet<string>();
        SniffEvent? next = null;
        for (int i = events.FirstOfPacket(from); i < events.Count && events[i].Packet <= to; ++i)
        {
            var e = events[i];
            if (e.Packet > from && next == null && deeds.Any(d => QuestScenes.IsSame(d, e)))
                next = e;
            else if (e is { Type: SniffEventType.Chat, Guid: { } speaker } && actors.Contains(speaker))
            {
                if (next == null)
                    speakers.Add(speaker);
                else if (speakers.Contains(speaker))
                    return null;
            }
        }
        return next;
    }

    /// <summary>The answer to what the player did comes sooner.</summary>
    private const int AnswerMs = 1000;

    /// <summary>The player asks for the same once more, e.g. "Did I miss it?", and the first line is said again.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="actors">of the scene</param>
    /// <param name="from">the first packet of the scene</param>
    /// <param name="to">the last one</param>
    /// <returns>what the player did, null = it is played only once</returns>
    private static SniffEvent? PlayedAgain(IReadOnlyList<SniffEvent> events, IReadOnlyList<string> actors, int from, int to)
    {
        SniffEvent? first = null, asked = null;
        for (int i = events.FirstOfPacket(from); i < events.Count && events[i].Packet <= to; ++i)
        {
            var e = events[i];
            if (e.Packet > from && e.Type == SniffEventType.GossipSelect && e.Guid != null && actors.Contains(e.Guid))
                asked = e;
            if (e is not { Type: SniffEventType.Chat, Guid: { } speaker, Text.Length: > 0 } || !actors.Contains(speaker))
                continue;
            if (first == null)
                first = e;
            else if (asked != null && speaker == first.Guid && e.Text == first.Text && e.TimeMs - asked.TimeMs <= AnswerMs)
                return asked;
        }
        return null;
    }
}
