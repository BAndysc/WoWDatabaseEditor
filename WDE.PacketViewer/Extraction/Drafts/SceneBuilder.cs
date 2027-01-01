using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

public static class SceneBuilder
{
    /// <summary>A walk is 2.5 yd/s.</summary>
    private const float WalkMaxSpeed = 4.5f;
    /// <summary>The same pause in two plays of a scene can differ that much: a walk begins somewhere else.</summary>
    private const int RepeatToleranceMs = 5000;

    /// <summary>A walk of two plays ends there.</summary>
    private const float SamePlaceYards = 5;
    /// <summary>A line and its gesture in another play.</summary>
    private const int SameLineMs = 1500;
    /// <summary>Steps this close are the same moment, less than it is only how the packets came.</summary>
    public const int SameMomentMs = 100;

    public static List<SceneStep> Build(SniffEventCollector sniff, HashSet<string> actors, IReadOnlyDictionary<string, SniffObjectInfo> objects,
        int fromPacket, int toPacket, IDbcSpellService spells, string? mainActor = null)
    {
        var steps = SceneStepReader.Read(sniff.Events, actors, objects, fromPacket, toPacket, spells, mainActor, player: sniff.PlayerTrack, visits: sniff.Visits);
        // (it is at its own place then)
        if (steps is [.., { ToHome: true }, { Kind: SceneStepKind.Cast, TargetsSelf: true } last])
            last.Rest = SceneRest.Find(sniff, last.Entry, last.Id, spells);
        return steps;
    }

    /// <summary>Tells the actors of one entry apart, in the order of the actors: the main one is the first of its entry.
    /// Returns the actors of the entries which have more than one.</summary>
    public static List<SceneStep> NumberActors(IReadOnlyList<SceneStep> steps, IReadOnlyList<string> actors, uint mainEntry)
    {
        var numbers = new Dictionary<string, int> { [actors[0]] = 1 };
        var counts = new Dictionary<uint, int> { [mainEntry] = 1 };
        foreach (var step in steps.Where(s => s.Actor != null).DistinctBy(s => s.Actor).OrderBy(s => IndexOf(actors, s.Actor!)))
        {
            if (step.Actor == actors[0])
                continue;
            var number = counts[step.Entry] = counts.GetValueOrDefault(step.Entry) + 1;
            numbers[step.Actor!] = number;
        }
        foreach (var step in steps)
        {
            step.Number = step.Actor != null ? numbers[step.Actor] : 1;
            step.SummonedNumber = step.SummonedActor != null ? numbers.GetValueOrDefault(step.SummonedActor) : 0;
        }
        return steps.Where(s => s.Actor != null && counts[s.Entry] > 1).DistinctBy(s => s.Actor).OrderBy(s => s.Entry).ThenBy(s => s.Number).ToList();
    }

    private static int IndexOf(IReadOnlyList<string> actors, string actor)
    {
        for (int i = 0; i < actors.Count; ++i)
            if (actors[i] == actor)
                return i;
        return actors.Count;
    }

    public static bool IsStep(SniffEvent e) => KindOf(e) != null;

    internal static SceneStepKind? KindOf(SniffEvent e) => e.Type switch
    {
        SniffEventType.Chat => string.IsNullOrEmpty(e.Text) ? null : SceneStepKind.Talk,
        SniffEventType.Emote => SceneStepKind.Emote,
        SniffEventType.Sound or SniffEventType.ObjectSound => SceneStepKind.Sound,
        SniffEventType.SpellCast or SniffEventType.SpellCastStart => SceneStepKind.Cast,
        SniffEventType.Move => e.Falls == true ? null : SceneStepKind.Move,
        SniffEventType.Jump => SceneStepKind.Jump,
        SniffEventType.Teleported => SceneStepKind.Teleport,
        SniffEventType.Despawn => SceneStepKind.Despawn,
        SniffEventType.Turn => SceneStepKind.Turn,
        SniffEventType.StandState => SceneStepKind.StandState,
        SniffEventType.EmoteState => SceneStepKind.EmoteState,
        SniffEventType.AnimKitOneshot => SceneStepKind.AnimKit,
        SniffEventType.AnimKitSet => SceneStepKind.AnimKitState,
        SniffEventType.NpcFlagsChanged => SceneStepKind.AddNpcFlags,
        SniffEventType.UnitFlagsChanged => SceneStepKind.AddUnitFlags,
        SniffEventType.FactionChanged => SceneStepKind.Faction,
        SniffEventType.EquipmentChanged => SceneStepKind.Equip,
        SniffEventType.EntryChanged => SceneStepKind.UpdateTemplate,
        _ => null
    };

    /// <summary>In the middle between the walk and the run of the creature, when the sniff has its speeds.</summary>
    internal static float FastestWalkOf(SniffObjectInfo? creature) =>
        creature?.Look is { SpeedWalk: > 0, SpeedRun: > 0 } look && PathTravel.WalkSpeed * look.SpeedWalk is var walk
            && PathTravel.RunSpeed * look.SpeedRun is var run && run > walk ? (walk + run) / 2 : WalkMaxSpeed;

    internal static float? FacingAfter(SniffEvent e, SniffObjectInfo? target)
    {
        if (e.Orientation is { } orientation)
            return orientation;
        if (e.Position is not { } at || target is not { ObjectType: not UniversalHighGuid.Player, FirstPosition: { } to })
            return null;
        var angle = MathF.Atan2(to[1] - at[1], to[0] - at[0]);
        return angle < 0 ? angle + MathF.Tau : angle;
    }

    /// <summary>One play of a scene. Anchors: the times of the same step in the scene and in the play.</summary>
    public sealed record ScenePlay(string Actor, int Packet, long TimeMs, List<(long scene, long play)> Anchors)
    {
        /// <summary>The actor played other gestures than in the scene, at the same moments.</summary>
        public bool HasOtherGestures { get; init; }

        /// <summary>The actor gave this quest right before, null = none.</summary>
        public uint? Quest { get; init; }

        /// <summary>It is the scene itself: all its lines are known.</summary>
        public bool IsScene => Anchors[0].scene == Anchors[0].play;

        /// <summary>The time in the scene of a moment of the play, by the closest step which both have.</summary>
        public long ToSceneTime(long playTime)
        {
            var closest = Anchors[0];
            foreach (var anchor in Anchors)
                if (Math.Abs(anchor.play - playTime) < Math.Abs(closest.play - playTime))
                    closest = anchor;
            return playTime - closest.play + closest.scene;
        }
    }

    /// <summary>Removes the actors which begin the same way as an actor before them of the same entry, but later:
    /// every creature of the entry reacts so, it is not one scene. Returns how many were removed.</summary>
    public static int RemoveRepeatingActors(List<string> actors, IReadOnlyList<SniffEvent> events, int fromPacket, int toPacket)
    {
        var firsts = actors.Distinct().Select(a => events.FirstOrDefault(e => e.Guid == a && e.Packet >= fromPacket && e.Packet <= toPacket && KindOf(e) != null))
            .Where(e => e != null).ToDictionary(e => e!.Guid!, e => e!);
        var kept = new List<SniffEvent>();
        int before = actors.Count;
        foreach (var actor in actors.ToList())
        {
            if (!firsts.TryGetValue(actor, out var first))
                continue;
            // moves are to other places
            if (first.Type is not (SniffEventType.Move or SniffEventType.Jump) && kept.Any(k =>
                k.Entry == first.Entry && k.Guid != first.Guid && first.TimeMs - k.TimeMs > SameLineMs && IsSame(k, first)))
                actors.Remove(actor);
            else
                kept.Add(first);
        }
        return before - actors.Count;
    }

    /// <summary>The time of the first step of the scene.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="steps">as they were built: with the one at 0</param>
    public static long StartOf(IReadOnlyList<SniffEvent> events, IReadOnlyList<SceneStep> steps)
    {
        var first = steps.First(s => s.Time == 0).Packet;
        return events.First(e => e.Packet == first).TimeMs;
    }

    /// <summary>What the actor does in the scene.</summary>
    public static List<SniffEvent> SceneOf(IReadOnlyList<SniffEvent> events, string actor, int fromPacket, int toPacket) =>
        events.Where(e => e.Guid == actor && e.Packet >= fromPacket && e.Packet <= toPacket && TellsPlay(e)).ToList();

    /// <summary>All plays of the scene by the actor, the given one too: the actor does most of the same things with
    /// the same pauses.</summary>
    public static List<ScenePlay> FindPlays(IReadOnlyList<SniffEvent> scene, IReadOnlyList<SniffEvent> events, string actor)
    {
        var plays = FindPlays(scene, events, actor, IsSame);
        // (it goes somewhere and talks there without words: a random gesture each time)
        if (plays.Count <= 1 && scene is [{ Type: SniffEventType.Move }, ..] && scene.Count(IsGesture) >= FewestGestures)
            return [.. FindPlays(scene, events, actor, (a, b) => IsGesture(a) && IsGesture(b) || IsSame(a, b)).Select(p => p with { HasOtherGestures = true })];
        return plays;
    }

    /// <summary>With fewer the walk is all that is the same.</summary>
    private const int FewestGestures = 3;

    private static bool IsGesture(SniffEvent e) => e is { Type: SniffEventType.Emote, Emote: > 0 };

    private static List<ScenePlay> FindPlays(IReadOnlyList<SniffEvent> scene, IReadOnlyList<SniffEvent> events, string actor, Func<SniffEvent, SniffEvent, bool> isSame)
    {
        var plays = new List<ScenePlay>();
        if (scene.Count == 0)
            return plays;
        var all = events.Where(e => e.Guid == actor && TellsPlay(e)).ToList();
        var length = scene[^1].TimeMs - scene[0].TimeMs;
        var busyUntil = long.MinValue;
        for (int i = 0; i < all.Count; ++i)
        {
            if (all[i].TimeMs < busyUntil || !isSame(all[i], scene[0]))
                continue;
            var anchors = new List<(long scene, long play)>();
            int next = i;
            long sceneTime = scene[0].TimeMs, playTime = all[i].TimeMs;
            foreach (var step in scene)
            {
                var expected = playTime + step.TimeMs - sceneTime;
                for (int j = next; j < all.Count && all[j].TimeMs <= expected + RepeatToleranceMs; ++j)
                {
                    if (all[j].TimeMs < expected - RepeatToleranceMs || !isSame(all[j], step))
                        continue;
                    next = j + 1;
                    sceneTime = step.TimeMs;
                    playTime = all[j].TimeMs;
                    anchors.Add((sceneTime, playTime));
                    break;
                }
            }
            if (anchors.Count < 3 || anchors.Count * 2 < scene.Count)
                continue;
            plays.Add(new ScenePlay(actor, all[i].Packet, all[i].TimeMs, anchors) { Quest = QuestBefore(events, actor, all[i]) });
            busyUntil = Math.Max(playTime, all[i].TimeMs + length) + 1;
        }
        return plays;
    }

    /// <summary>An actor begins to talk so soon after it gave the quest.</summary>
    private const int QuestStartMs = 5000;

    /// <summary>Takes away the plays which begin with another quest of the actor: it only begins them in the same way.</summary>
    /// <param name="plays">of the scene</param>
    /// <param name="scene">what the actor does in it</param>
    /// <param name="events">of the sniff with the scene</param>
    /// <returns>the ones which were removed</returns>
    public static IReadOnlyList<ScenePlay> RemoveOtherQuests(List<ScenePlay> plays, IReadOnlyList<SniffEvent> scene, IReadOnlyList<SniffEvent> events)
    {
        if (scene.Count == 0 || QuestBefore(events, scene[0].Guid!, scene[0]) is not { } quest)
            return [];
        List<ScenePlay> others = [.. plays.Where(p => p.Quest is { } its && its != quest)];
        plays.RemoveAll(others.Contains);
        return others;
    }

    private static uint? QuestBefore(IReadOnlyList<SniffEvent> events, string actor, SniffEvent begin)
    {
        uint? quest = null;
        for (int i = events.FirstAt(begin.TimeMs - QuestStartMs); i < events.Count && events[i].Packet <= begin.Packet; ++i)
            if (events[i].Type == SniffEventType.QuestAccept && events[i].Guid == actor)
                quest = events[i].Quest;
        return quest;
    }

    /// <summary>Adds the lines which are only in other plays: a text is sent to near players only, emotes and moves are
    /// seen from far away. The entries are the ones of the actors, the main one is the actor of the play.</summary>
    /// <param name="steps">of the scene, they get the lines</param>
    /// <param name="sceneStart">in the sniff</param>
    /// <param name="play">another one</param>
    /// <param name="events">of the sniff with the other play</param>
    /// <param name="entries">of the actors</param>
    /// <param name="mainEntry">of the actor of the play</param>
    /// <param name="places">of the scene: a line which the player would have heard is not said in it. null = nobody knows</param>
    /// <param name="notSaid">gets those lines, e.g. of another end of a fight</param>
    /// <returns>the lines which were added</returns>
    public static List<SceneStep> AddUnheardLines(List<SceneStep> steps, long sceneStart, ScenePlay play, IReadOnlyList<SniffEvent> events, IReadOnlySet<uint> entries, uint mainEntry,
        ActorPlaces? places = null, ICollection<SniffEvent>? notSaid = null)
    {
        var added = new List<SceneStep>();
        if (steps.Count == 0 || play.IsScene)
            return added;
        var end = steps[^1].Time;
        foreach (var e in events)
        {
            if (e.Type != SniffEventType.Chat || e.Entry is not { } entry || !entries.Contains(entry) || string.IsNullOrEmpty(e.Text) || entry == mainEntry && e.Guid != play.Actor)
                continue;
            var time = play.ToSceneTime(e.TimeMs) - sceneStart;
            if (time < -SameLineMs || time > end + RepeatToleranceMs ||
                steps.Any(s => s.Kind == SceneStepKind.Talk && s.Entry == entry && (s.Text == e.Text || s.OtherTexts.Contains(e.Text))))
                continue;
            // (the player did something in that play, e.g. was greeted: that is an event of its own)
            if (IsAnswerToHit(e))
                continue;
            var emote = (uint)(e.Emote ?? 0);
            var at = steps.FindIndex(s => s.Entry == entry && Math.Abs(s.Time - time) < SameLineMs && s.Id == emote &&
                                          (s.Kind == SceneStepKind.Talk || s.Kind == SceneStepKind.Emote && emote != 0));
            // the player heard another line then, so this one was not said: a random one of them is, each with its own gesture
            if (at == -1)
                at = steps.FindIndex(s => s.Kind == SceneStepKind.Talk && s.Actor != null && s.Entry == entry && Math.Abs(s.Time - time) <= SameMomentMs &&
                                          steps.TrueForAll(other => other.Entry != entry || other.Actor == s.Actor) && !IsSaidIn(s, e));
            if (at != -1 && steps[at].Kind == SceneStepKind.Talk)
            {
                steps[at].Others.Add(SpokenLine.Of(e));
                added.Add(steps[at]);
                continue;
            }
            if (at == -1 && places?.IsHeard(entry, time, (CreatureTextType?)e.ChatType) == true)
            {
                notSaid?.Add(e);
                continue;
            }
            // the gesture is a part of the line
            var step = new SceneStep { Kind = SceneStepKind.Talk, Entry = entry, Actor = at != -1 ? steps[at].Actor : null,
                Time = at != -1 ? steps[at].Time : Math.Max(time, 0), Id = emote, Text = e.Text,
                ChatType = e.ChatType, Language = e.Language, Voice = e.Sound ?? 0, TargetsSelf = true };
            if (at != -1)
                steps[at] = step;
            else
            {
                at = steps.FindIndex(s => s.Time > step.Time);
                steps.Insert(at == -1 ? steps.Count : at, step);
            }
            added.Add(step);
        }
        return added;

        // in the middle of the other play a spell of the player hits it
        bool IsAnswerToHit(SniffEvent line)
        {
            for (int i = events.FirstAt(line.TimeMs - SceneTrigger.MaxAnswerMs); i < events.Count && events[i].TimeMs <= line.TimeMs; ++i)
                if (SceneTrigger.IsSpellOfPlayer(events[i]) && line.Guid is { } speaker && events[i].IsOn(speaker) && play.ToSceneTime(events[i].TimeMs) - sceneStart > SameMomentMs)
                    return true;
            return false;
        }

        // in the other play, together with its line
        bool IsSaidIn(SceneStep line, SniffEvent other)
        {
            for (int i = events.FirstAt(other.TimeMs - SameLineMs); i < events.Count && events[i].TimeMs <= other.TimeMs + SameLineMs; ++i)
                if (events[i].Type == SniffEventType.Chat && events[i].Entry == other.Entry && line.Texts.Contains(events[i].Text))
                    return true;
            return false;
        }
    }

    /// <summary>It turns to the player when it is talked to, too.</summary>
    private static bool TellsPlay(SniffEvent e) => KindOf(e) is not (null or SceneStepKind.Turn);

    private static bool IsSame(SniffEvent a, SniffEvent b)
    {
        // a line which was not heard is only its gesture, and a line can be a random one of several
        if (a.Type is SniffEventType.Chat or SniffEventType.Emote && b.Type is SniffEventType.Chat or SniffEventType.Emote)
            return a.Emote == b.Emote && (a.Emote is > 0 || a.Text == b.Text);
        if (a.Type is SniffEventType.Move or SniffEventType.Jump or SniffEventType.Teleported && ScenePosition.Of(a.Position) is { } to && ScenePosition.Of(b.Position) is { } other && to.DistanceTo(other) > SamePlaceYards)
            return false;
        return a.Type == b.Type && a.Id == b.Id && a.Spell == b.Spell && a.Sound == b.Sound && a.Equipment == b.Equipment;
    }
}
