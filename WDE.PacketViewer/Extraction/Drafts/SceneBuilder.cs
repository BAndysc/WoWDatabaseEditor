using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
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
    /// <summary>Radians.</summary>
    private const float SameFacing = 0.05f;
    /// <summary>A line and its gesture in another play.</summary>
    private const int SameLineMs = 1500;
    /// <summary>Steps this close are the same moment, less than it is only how the packets came.</summary>
    public const int SameMomentMs = 100;
    /// <summary>A cast can end so much later than its cast time.</summary>
    private const int LateMs = 500;
    private const int SpawnAfterLineMs = 1000;

    public static List<SceneStep> Build(SniffEventCollector sniff, HashSet<string> actors, IReadOnlyDictionary<string, SniffObjectInfo> objects,
        int fromPacket, int toPacket, IDbcSpellService spells, string? mainActor = null)
    {
        var steps = new List<SceneStep>();
        long? start = null;
        long lastTime = 0;
        var triggered = new HashSet<(string caster, uint spell)>();
        var facings = new Dictionary<string, (string? target, float? orientation)>();
        var appeared = new Dictionary<string, long>();
        var spawnedAt = new Dictionary<string, long>();
        var ownCasts = new HashSet<(string Caster, uint Spell)>();
        // who came before anybody did something
        var early = new List<SniffEvent>();
        foreach (var e in sniff.Events)
        {
            if (e is { Type: SniffEventType.Spawn, Guid: { } spawned })
                spawnedAt[spawned] = e.TimeMs;
            if (e.Packet < fromPacket || e.Packet > toPacket || e.Guid == null || !actors.Contains(e.Guid) || e.Entry is not { } entry)
                continue;
            if (e.Type == SniffEventType.Spawn && start is { } sceneStart)
            {
                appeared[e.Guid] = e.TimeMs - sceneStart;
                // the packet of its first line can come before the one with the speaker
                if (steps.Find(s => s.Actor == e.Guid) is { AppearedAt: null, Time: var firstLine } && e.TimeMs - sceneStart - firstLine <= SpawnAfterLineMs)
                {
                    appeared[e.Guid] = firstLine;
                    foreach (var step in steps.Where(s => s.Actor == e.Guid))
                        step.AppearedAt = firstLine;
                }
            }
            if (e.Type == SniffEventType.Spawn && SummonOf(e) is { } summon)
            {
                if (start == null)
                    early.Add(e);
                else
                    steps.Add(summon(lastTime = TimeOf(e)));
                continue;
            }
            var kind = KindOf(e);
            if (kind == null)
                continue;
            if (kind == SceneStepKind.Turn)
            {
                if (facings.TryGetValue(e.Guid, out var before) && before.target == e.Target &&
                    (e.Target != null || before.orientation is { } old && e.Orientation is { } now && MathF.Abs(MathF.IEEERemainder(old - now, MathF.Tau)) < SameFacing))
                    continue;
                facings[e.Guid] = (e.Target, e.Orientation);
            }
            else if (kind == SceneStepKind.Move)
                facings.Remove(e.Guid);
            else if (kind == SceneStepKind.AddNpcFlags)
            {
                if (e.OldValue is not { } oldFlags)
                    continue;
                var (added, removed) = ((e.Id ?? 0) & ~(uint)oldFlags, (uint)oldFlags & ~(e.Id ?? 0));
                foreach (var (change, flags) in new[] { (SceneStepKind.RemoveNpcFlags, removed), (SceneStepKind.AddNpcFlags, added) })
                    if (flags != 0)
                        steps.Add(new SceneStep { Kind = change, Entry = entry, Actor = e.Guid, Time = lastTime = TimeOf(e), Packet = e.Packet, Id = flags, TargetsSelf = true });
                continue;
            }
            if (kind == SceneStepKind.Cast)
            {
                var spell = e.Spell ?? 0;
                if (spell == CombatObserver.SpellDazed || e.ByPlayer == true)
                    continue;
                ownCasts.Add((e.Guid, spell));
                // casted by the spell before it, or the end of a cast which is in the scene already
                if (e.TriggeredBy is { } parent && !IsOfOwnSpawn(e, parent) || triggered.Contains((e.Guid, spell)) || e.Type == SniffEventType.SpellCast && steps.Any(s => s.Kind == SceneStepKind.Cast && s.Actor == e.Guid && s.Id == spell && !IsOnOther(s, e) &&
                        e.TimeMs - start - s.Time <= (spells.GetSpellCastingTime(spell)?.TotalMilliseconds ?? 0) + LateMs))
                    continue;
                if (spells.Exists(spell))
                    for (int i = 0, count = spells.GetSpellEffectsCount(spell); i < count; ++i)
                        if (spells.GetSpellEffectTriggerSpell(spell, i) is var child && child != 0 && child != spell)
                            triggered.Add((e.Guid, child));
            }

            var time = lastTime = TimeOf(e);
            var targetInfo = e.Target != null ? objects.GetValueOrDefault(e.Target) : null;
            steps.Add(new SceneStep
            {
                Kind = kind.Value, Entry = entry, Actor = e.Guid, AppearedAt = appeared.TryGetValue(e.Guid, out var since) ? since : null, Time = time, Packet = e.Packet, Text = e.Text, Voice = kind == SceneStepKind.Talk ? e.Sound ?? 0 : 0, ChatType = e.ChatType, Language = e.Language, Position = e.Position,
                Orientation = kind == SceneStepKind.Move ? FacingAfter(e, targetInfo) : kind == SceneStepKind.Turn ? e.Orientation : null, Previous = kind == SceneStepKind.StandState ? (uint)(e.OldValue ?? 0) : 0,
                Route = kind == SceneStepKind.Move ? SceneRoute.Of(e) : null,
                Runs = kind == SceneStepKind.Move && SceneRoute.SpeedOf(e) > FastestWalkOf(objects.GetValueOrDefault(e.Guid)),
                Jump = kind == SceneStepKind.Jump && e.DurationMs is { } inAir && e.Value is { } gravity ? JumpSpeed.Of(SceneRoute.SpeedOf(e) * inAir / 1000, inAir / 1000f, (float)gravity) : null,
                Id = kind switch
                {
                    SceneStepKind.Cast => e.Spell ?? 0,
                    SceneStepKind.Emote or SceneStepKind.Talk => (uint)(e.Emote ?? 0),
                    SceneStepKind.Sound => e.Sound ?? 0,
                    SceneStepKind.StandState or SceneStepKind.EmoteState or SceneStepKind.AnimKit or SceneStepKind.AnimKitState => e.Id ?? 0,
                    SceneStepKind.Faction => objects.GetValueOrDefault(e.Guid)?.Faction == e.Id ? 0 : e.Id ?? 0,
                    _ => 0
                },
                TargetsSelf = e.Target == null || e.Target == e.Guid,
                TargetsPlayer = targetInfo?.ObjectType == UniversalHighGuid.Player,
                TargetEntry = targetInfo is { Entry: > 0, ObjectType: UniversalHighGuid.Creature or UniversalHighGuid.Vehicle } ? targetInfo.Entry : null
            });
        }
        if (start is { } first)
            steps.InsertRange(0, early.Select(e => SummonOf(e)!(e.TimeMs - first)));
        return steps;

        // (a spell summons on its own)
        Func<long, SceneStep>? SummonOf(SniffEvent e)
        {
            if (mainActor == null || e.Guid == mainActor || e.Position == null || objects.GetValueOrDefault(e.Guid!) is not { CreatedBySpell: null or 0 } summoned)
                return null;
            var by = summoned.SummonedBy is { } summoner && actors.Contains(summoner) && objects.ContainsKey(summoner) ? summoner : mainActor;
            return time => new SceneStep
            {
                Kind = SceneStepKind.Summon, Entry = objects[by].Entry, Actor = by, Time = time, Packet = e.Packet, Id = e.Entry!.Value, SummonedActor = e.Guid,
                Position = e.Position, Orientation = e.Orientation ?? summoned.FirstOrientation, TargetsSelf = true, IsSummonerUnknown = summoned.SummonedBy == null
            };
        }

        // its script does it when it spawns: the spell which summons it is still going on
        bool IsOfOwnSpawn(SniffEvent e, uint parent) => !ownCasts.Contains((e.Guid!, parent)) && spawnedAt.TryGetValue(e.Guid!, out var spawn) && e.TimeMs - spawn <= SameMomentMs;

        // several casts at once, each on another creature
        bool IsOnOther(SceneStep cast, SniffEvent e) => cast.TargetEntry is { } known && e.Target is { } target && objects.GetValueOrDefault(target) is { IsCreature: true, Entry: not 0 } info && info.Entry != known;

        long TimeOf(SniffEvent e)
        {
            start ??= e.TimeMs;
            var time = e.TimeMs - start.Value;
            return time - lastTime < SameMomentMs ? lastTime : time;
        }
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

    private static SceneStepKind? KindOf(SniffEvent e) => e.Type switch
    {
        SniffEventType.Chat => string.IsNullOrEmpty(e.Text) ? null : SceneStepKind.Talk,
        SniffEventType.Emote => SceneStepKind.Emote,
        SniffEventType.Sound or SniffEventType.ObjectSound => SceneStepKind.Sound,
        SniffEventType.SpellCast or SniffEventType.SpellCastStart => SceneStepKind.Cast,
        SniffEventType.Move => e.Falls == true ? null : SceneStepKind.Move,
        SniffEventType.Jump => SceneStepKind.Jump,
        SniffEventType.Despawn => SceneStepKind.Despawn,
        SniffEventType.Turn => SceneStepKind.Turn,
        SniffEventType.StandState => SceneStepKind.StandState,
        SniffEventType.EmoteState => SceneStepKind.EmoteState,
        SniffEventType.AnimKitOneshot => SceneStepKind.AnimKit,
        SniffEventType.AnimKitSet => SceneStepKind.AnimKitState,
        SniffEventType.NpcFlagsChanged => SceneStepKind.AddNpcFlags,
        SniffEventType.FactionChanged => SceneStepKind.Faction,
        _ => null
    };

    /// <summary>In the middle between the walk and the run of the creature, when the sniff has its speeds.</summary>
    private static float FastestWalkOf(SniffObjectInfo? creature) =>
        creature?.Look is { SpeedWalk: > 0, SpeedRun: > 0 } look && PathTravel.WalkSpeed * look.SpeedWalk is var walk && PathTravel.RunSpeed * look.SpeedRun is var run && run > walk ? (walk + run) / 2 : WalkMaxSpeed;

    private static float? FacingAfter(SniffEvent e, SniffObjectInfo? target)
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
            if (first.Type is not (SniffEventType.Move or SniffEventType.Jump) && kept.Any(k => k.Entry == first.Entry && k.Guid != first.Guid && first.TimeMs - k.TimeMs > SameLineMs && IsSame(k, first)))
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
        var plays = new List<ScenePlay>();
        if (scene.Count == 0)
            return plays;
        var all = events.Where(e => e.Guid == actor && TellsPlay(e)).ToList();
        var length = scene[^1].TimeMs - scene[0].TimeMs;
        var busyUntil = long.MinValue;
        for (int i = 0; i < all.Count; ++i)
        {
            if (all[i].TimeMs < busyUntil || !IsSame(all[i], scene[0]))
                continue;
            var anchors = new List<(long scene, long play)>();
            int next = i;
            long sceneTime = scene[0].TimeMs, playTime = all[i].TimeMs;
            foreach (var step in scene)
            {
                var expected = playTime + step.TimeMs - sceneTime;
                for (int j = next; j < all.Count && all[j].TimeMs <= expected + RepeatToleranceMs; ++j)
                {
                    if (all[j].TimeMs < expected - RepeatToleranceMs || !IsSame(all[j], step))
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
            plays.Add(new ScenePlay(actor, all[i].Packet, all[i].TimeMs, anchors));
            busyUntil = Math.Max(playTime, all[i].TimeMs + length) + 1;
        }
        return plays;
    }

    /// <summary>Adds the lines which are only in other plays: a text is sent to near players only, emotes and moves are
    /// seen from far away. Returns the lines which were added. The entries are the ones of the actors, the main one is the actor of the play.</summary>
    public static List<SceneStep> AddUnheardLines(List<SceneStep> steps, long sceneStart, ScenePlay play, IReadOnlyList<SniffEvent> events, IReadOnlySet<uint> entries, uint mainEntry)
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
            var emote = (uint)(e.Emote ?? 0);
            var at = steps.FindIndex(s => s.Entry == entry && Math.Abs(s.Time - time) < SameLineMs && s.Id == emote &&
                                          (s.Kind == SceneStepKind.Talk || s.Kind == SceneStepKind.Emote && emote != 0));
            if (at != -1 && steps[at].Kind == SceneStepKind.Talk)
            {
                steps[at].Others.Add(SpokenLine.Of(e));
                added.Add(steps[at]);
                continue;
            }
            // the gesture is a part of the line
            var step = new SceneStep { Kind = SceneStepKind.Talk, Entry = entry, Actor = at != -1 ? steps[at].Actor : null, Time = at != -1 ? steps[at].Time : Math.Max(time, 0), Id = emote, Text = e.Text,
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
    }

    /// <summary>It turns to the player when it is talked to, too.</summary>
    private static bool TellsPlay(SniffEvent e) => KindOf(e) is not (null or SceneStepKind.Turn);

    private static bool IsSame(SniffEvent a, SniffEvent b)
    {
        // a line which was not heard is only its gesture, and a line can be a random one of several
        if (a.Type is SniffEventType.Chat or SniffEventType.Emote && b.Type is SniffEventType.Chat or SniffEventType.Emote)
            return a.Emote == b.Emote && (a.Emote is > 0 || a.Text == b.Text);
        if (a.Type is SniffEventType.Move or SniffEventType.Jump && ScenePosition.Of(a.Position) is { } to && ScenePosition.Of(b.Position) is { } other && to.DistanceTo(other) > SamePlaceYards)
            return false;
        return a.Type == b.Type && a.Id == b.Id && a.Spell == b.Spell && a.Sound == b.Sound;
    }
}
