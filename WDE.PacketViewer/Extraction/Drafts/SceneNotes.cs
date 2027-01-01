using System;
using System.Collections.Generic;
using System.Linq;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>What the draft of a scene can't show, for the one who reviews it.</summary>
public static class SceneNotes
{
    private const int MaxShown = 5;
    private const int GoneMs = 2000;
    /// <summary>What an actor does that long after the player can be the answer.</summary>
    private const int AnswerMs = 1500;
    /// <summary>Who gave a quest or took it often waits a moment before it talks.</summary>
    private const int AnswerToQuestMs = 4000;

    public const string PreventsDeath = "The draft has an event of the spawn which prevents the death, so the creature is still there to give up. " +
        "It stops the fight first: test on a server that it stays where it is then";
    public static string NoAnimKit(SceneStep step) => $"{step.Entry} plays the animation kit {step.Id} at {step.Time} ms (packet {step.Packet}): the scripts of this core can't do it, it is left out";
    public static string NotWritten(SceneStep step) => $"{step.Entry}: the step {step.Kind} {step.Id} at {step.Time} ms (packet {step.Packet}) lacks something the scripts of this core need, it is left out";
    public static string NoUnitFlags(SceneStep step) => $"{step.Entry} changes its unit flag 0x{step.Id:X} at {step.Time} ms (packet {step.Packet}): the scripts of this core can't do it, it is left out";

    /// <summary>The actors which a step of the scene brings: it summons them, or casts the spell which does.</summary>
    /// <param name="steps">of the scene</param>
    /// <param name="actors">the guids</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="spells">one can make the player cast the other one which summons</param>
    public static HashSet<string> SummonedBy(IReadOnlyList<SceneStep> steps, IEnumerable<string> actors, IReadOnlyDictionary<string, SniffObjectInfo> objects, IDbcSpellService spells)
    {
        var summoned = steps.Select(s => s.SummonedActor).OfType<string>().ToHashSet();
        summoned.UnionWith(actors.Where(guid => objects.GetValueOrDefault(guid) is { CreatedBySpell: > 0 and var spell } info &&
            steps.Any(s => s.Id == spell && (s.Kind == SceneStepKind.PlayerCast || s.Kind == SceneStepKind.Cast && (info.SummonedBy == null || info.SummonedBy == s.Actor))
                || s.Kind == SceneStepKind.Cast && spells.TriggeredSpells(s.Id).Contains(spell))));
        return summoned;
    }

    /// <summary>Actors which came together with the main one: no step of the draft summons them.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="actors">the guids, the main one first</param>
    /// <param name="steps">of the scene: they can summon some of them</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="spells">for the names</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    /// <param name="trigger">what starts it: a quest casts its own spell</param>
    public static IEnumerable<string> OfSpawnsBefore(IReadOnlyList<SniffEvent> events, IReadOnlyList<string> actors, IReadOnlyList<SceneStep> steps,
        IReadOnlyDictionary<string, SniffObjectInfo> objects, IDbcSpellService spells, long startMs, SceneTrigger? trigger = null)
    {
        var summoned = SummonedBy(steps, actors, objects, spells);
        var spawns = new List<(int Index, uint? Spell)>();
        for (int i = events.FirstAt(startMs - SceneTrigger.MaxDelay); i < events.Count && events[i].TimeMs <= startMs; ++i)
            if (events[i] is { Type: SniffEventType.Spawn, Guid: { } guid } && guid != actors[0] && actors.Contains(guid) && !summoned.Contains(guid))
                spawns.Add((i, objects.GetValueOrDefault(guid)?.CreatedBySpell));
        // one spell can summon all of them
        foreach (var together in spawns.GroupBy(s => (events[s.Index].Packet, s.Spell)))
        {
            // (the player does it, and no script)
            if (together.Key.Spell is > 0 and var ofItem && SummonsByPlayer.IsByItem(ofItem, events[together.First().Index].TimeMs, events))
                continue;
            var first = events[together.First().Index];
            var note = $"{Several(together.Select(s => events[s.Index].Entry))} spawned {(startMs - first.TimeMs).Seconds()} before the first step (packet {first.Packet}): " +
                (together.Key.Spell is > 0 and var spell
                    ? $"by {spells.Named(spell)}{CasterOf(events, together.First().Index, spell)}. The draft doesn't cast it, check that something does: a cast of the script, or the quest"
                    : "the draft doesn't do it, check that something does");
            // (without them the draft plays nothing)
            yield return together.Key.Spell is > 0 and var summons && trigger is { Kind: not (SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward) } && trigger.Id != summons && !spells.TriggeredSpells(trigger.Id).Contains(summons) ? DraftQuestion.Of(note) : note;
        }
    }

    private static string Several(IEnumerable<uint?> entries) => entries.Distinct().ToList() is { Count: > 1 } several ? $"{string.Join(", ", several)} are" : $"{entries.First()} is";

    /// <summary>A server casts nothing which it does not know.</summary>
    public static IEnumerable<string> OfUnknownSpells(IReadOnlyList<SceneStep> steps, SceneTrigger? trigger, IDbcSpellService spells)
    {
        if (spells.SpellCount == 0)
            return [];
        var ofTrigger = trigger is { Kind: SceneTriggerKind.UseItem, Id: var used } && !spells.Exists(used)
            ? (string[])[$"The scene seems to begin with the spell {used} of the player, which is not in the client data: no server has it, so the event never comes. Look for another reason, e.g. the health of the creature"] : [];
        return ofTrigger.Concat(steps.Where(s => s.Kind == SceneStepKind.Cast && !spells.Exists(s.Id)).Select(s => (s.Entry, s.Id)).Distinct()
            .Select(cast => $"{cast.Entry} casts {cast.Id}, which is not in the client data: the server needs the spell in its own tables, or casts nothing"));
    }

    /// <summary>Who falls does it on its own when nothing keeps it in the air any more, a script has no step for that.</summary>
    public static IEnumerable<string> OfFalls(IReadOnlyList<SniffEvent> events, IReadOnlyCollection<string> actors, int fromPacket, int toPacket, long startMs) =>
        events.Where(e => e is { Type: SniffEventType.Move, Falls: true, Guid: { } guid } && e.Packet >= fromPacket && e.Packet <= toPacket && actors.Contains(guid))
            .Select(e => $"{e.Entry} falls{(ScenePosition.Of(e.Position) is { } ground ? $" to the height {ground.Z:0.#}" : "")} at {e.TimeMs - startMs} ms (packet {e.Packet}): the draft has no step for it. " +
                "Spawned in the air it can stay there: take away what makes it hover or fly in that moment, or spawn it on the ground");

    /// <summary>The drafts cast on creatures and players, not at a place.</summary>
    public static IEnumerable<string> OfPlaces(IReadOnlyList<SceneStep> steps, IDbcSpellService spells) =>
        steps.Where(s => s is { Kind: SceneStepKind.Cast, TargetsSelf: true, Position: not null } && spells.NeedsPlace(s.Id)).DistinctBy(s => (s.Entry, s.Id))
            .Select(s => $"{s.Entry} casts {s.Id} at {ScenePosition.Of(s.Position)} (packet {s.Packet}), and nobody is hit there: the draft casts it on {s.Entry} itself, choose a target at that place");

    /// <summary>The draft lets the main actor summon them, but the sniff doesn't tell who does it.</summary>
    /// <param name="steps">of the scene</param>
    public static IEnumerable<string> OfSummons(IReadOnlyList<SceneStep> steps)
    {
        foreach (var step in steps.Where(s => s.NeedsSummon).DistinctBy(s => s.Id))
            yield return $"{step.Id} appears at {step.Time} ms (packet {step.Packet}) and nothing tells who summons it. " +
                $"The database has no spawn of it there, so the draft lets {step.Entry} summon it: when it is only a missing spawn, leave the summon out";
    }

    /// <summary>The conversation starts again: a player came back, or it is the next player.</summary>
    /// <param name="steps">of the scene</param>
    public static IEnumerable<string> OfRepeats(IReadOnlyList<SceneStep> steps)
    {
        var lines = steps.Where(s => s is { Kind: SceneStepKind.Talk, Text.Length: > 0 }).ToList();
        for (int i = 1; i < lines.Count; ++i)
            if (lines.FindIndex(0, i, l => l.Actor == lines[i].Actor && l.Text == lines[i].Text) is >= 0 and var first && i + 1 < lines.Count && i - first > 1 &&
                lines[first + 1].Actor == lines[i + 1].Actor && lines[first + 1].Text == lines[i + 1].Text && lines[i].Text != lines[i + 1].Text)
            {
                yield return $"{lines[i].Entry} and the others say the same lines again at {lines[i].Time} ms (packet {lines[i].Packet}): " +
                    "the conversation plays twice here, rather for each start of its own. Draft it once, up to the packet before";
                yield break;
            }
    }

    /// <summary>Lines whose text the sniff does not have.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="actors">the guids</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="startMs">when the draft starts in the sniff</param>
    public static IEnumerable<string> OfUnclearLines(IReadOnlyList<SniffEvent> events, IReadOnlySet<string> actors, int fromPacket, int toPacket, long startMs) =>
        events.Where(e => e.UnclearText != null && e.Packet >= fromPacket && e.Packet <= toPacket && e.Guid != null && actors.Contains(e.Guid)).Take(MaxShown)
            .Select(e => $"{e.Entry} says something at {e.TimeMs - startMs} ms (packet {e.Packet}) in {(SpokenLanguage)(e.Language ?? 0)}, " +
                "which the player does not understand: the sniff has only random words, the line is left out");

    /// <summary>In yards.</summary>
    private const float NearActors = SceneObjects.NearActors;
    /// <summary>A scene can be played some times in a sniff, what comes more often is a habit.</summary>
    private const int MaxPlays = 4;

    /// <summary>Creatures close to the actors which do something unusual during the scene: they can be actors, too.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="objects">all of the sniff by the guid</param>
    /// <param name="actors">the guids</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="startMs">when the draft starts in the sniff</param>
    public static IEnumerable<string> OfOthersNearby(IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects,
        IReadOnlySet<string> actors, int fromPacket, int toPacket, long startMs)
    {
        var places = actors.Select(a => objects.GetValueOrDefault(a)).OfType<SniffObjectInfo>().Where(o => o.FirstPosition != null).Select(o => (o.Map, At: PositionOf(o))).ToList();
        bool IsNear(SniffObjectInfo o) => o.FirstPosition != null && PositionOf(o) is var at && places.Any(p => p.Map == o.Map && Vector3.DistanceSquared(p.At, at) < NearActors * NearActors);
        // (the pets of players are not meant, but a scene can be only for the player who summons it)
        var isOfPlayer = actors.Any(a => objects.TryGetValue(a, out var actor) && actor.SummonedByPlayer);
        // (of several who are summoned together only one is drafted)
        var summons = actors.Select(a => objects.GetValueOrDefault(a)).Where(o => o?.CreatedBySpell is > 0).Select(o => (o!.Entry, o.CreatedBySpell)).ToHashSet();
        var others = new Dictionary<ActorHabit<string>, SniffEvent>();
        var fighters = new HashSet<string>();
        var partners = new HashSet<string>();
        foreach (var e in events)
        {
            if (e.Packet > toPacket)
                break;
            if (e.Packet >= fromPacket && PartnerOf(e, actors) is { } partner && objects.TryGetValue(partner, out var found) && found is { IsCreature: true, SummonedByPlayer: false }
                // (whom the player controls takes the side of the player)
                && (e.Guid != partner || found.BarSpells.Count == 0) && IsNear(found) && partners.Add(partner))
                yield return $"{found.Entry} ({partner}) is no actor, but {(e.Guid == partner ? $"its faction changes to {e.Id}" : $"{e.Entry} speaks to it")} at {e.TimeMs - startMs} ms (packet {e.Packet}): " +
                    "add it to the actors, else the draft lacks what it does";
            if (e.Packet < fromPacket || e.Guid is not { } guid || !e.IsOfCreature || actors.Contains(guid) || partners.Contains(guid))
                continue;
            if (e.InCombat == true || e.Type is SniffEventType.CombatEnter or SniffEventType.Death)
                fighters.Add(guid);
            else if (IsUnusual(e.Type) && objects.TryGetValue(guid, out var info) && (isOfPlayer || !info.SummonedByPlayer) && !summons.Contains((info.Entry, info.CreatedBySpell)) && IsNear(info))
                others.TryAdd(ActorHabit.Of(guid, e), e);
        }
        if (others.Count == 0)
            yield break;

        var habits = others.Values.Select(e => ActorHabit.Of(e.Entry ?? 0, e)).Distinct().ToDictionary(h => h, _ => 0);
        foreach (var e in events)
            if ((e.Packet < fromPacket || e.Packet > toPacket) && ActorHabit.Of(e.Entry ?? 0, e) is var habit && habits.TryGetValue(habit, out var times))
                habits[habit] = times + 1;
        foreach (var e in others.Values.Where(e => !fighters.Contains(e.Guid!) && habits[ActorHabit.Of(e.Entry ?? 0, e)] < MaxPlays).DistinctBy(e => e.Entry).Take(MaxShown))
            yield return $"{e.Entry} ({e.Guid}) is no actor, but it is close to them and does something unusual at {e.TimeMs - startMs} ms " +
                $"({e.Type}{(e.Spell is { } spell ? $" {spell}" : "")}, packet {e.Packet}): add it to the actors if it belongs to the scene";
    }

    /// <summary>Who takes part even when it fights, as the actors do: one of them speaks to it, or it changes sides together with one.</summary>
    private static string? PartnerOf(SniffEvent e, IReadOnlySet<string> actors) => e switch
    {
        { Type: SniffEventType.Chat, Guid: { } speaker, Target: { } listener } when actors.Contains(speaker) && !actors.Contains(listener) => listener,
        { Type: SniffEventType.FactionChanged, Guid: { } own } when !actors.Contains(own) => own,
        _ => null
    };

    /// <summary>Creatures which are only there for the scene, and are no actors: the draft doesn't summon them.</summary>
    /// <param name="spawns">their spawns</param>
    /// <param name="startMs">when the draft starts in the sniff</param>
    public static IEnumerable<string> OfMissingSummons(IEnumerable<SniffEvent> spawns, long startMs)
    {
        foreach (var same in spawns.GroupBy(s => s.Entry).Take(MaxShown))
            yield return $"{same.Key} comes with the scene {(same.Skip(1).Any() ? $"{same.Count()} times, first " : "")}at {same.First().TimeMs - startMs} ms (packet {same.First().Packet}) and is no actor, " +
                $"so the draft doesn't summon it: add {string.Join(", ", same.Take(MaxShown).Select(s => s.Guid))} to the actors";
    }

    private static bool IsUnusual(SniffEventType type) => type is SniffEventType.Chat or SniffEventType.Jump or SniffEventType.SpellCast or SniffEventType.Emote
        or SniffEventType.StandState or SniffEventType.EmoteState;

    private static Vector3 PositionOf(SniffObjectInfo o) => new(o.FirstPosition![0], o.FirstPosition[1], o.FirstPosition[2]);

    private static string CasterOf(IReadOnlyList<SniffEvent> events, int spawn, uint spell)
    {
        for (int i = spawn; i >= 0 && events[spawn].TimeMs - events[i].TimeMs <= SceneTrigger.MaxDelay; --i)
            if (events[i] is { Type: SniffEventType.SpellCast } cast && cast.Spell == spell)
                return $", cast by {(cast.IsOfCreature ? cast.Entry : cast.ObjectType == UniversalHighGuid.GameObject ? $"the object {cast.Entry}" : "the player")} (packet {cast.Packet})";
        return "";
    }

    /// <summary>Actors which come later, and which no step of the draft summons.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="steps">of the scene</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    /// <param name="spells">for the names</param>
    public static List<string> OfLateActors(IReadOnlyList<SniffEvent> events, IReadOnlyList<SceneStep> steps, IReadOnlyDictionary<string, SniffObjectInfo> objects, IDbcSpellService spells)
    {
        var late = steps.Where(s => s is { AppearedAt: > SceneBuilder.SameMomentMs, Actor: not null }).DistinctBy(s => s.Actor).ToList();
        var summoned = SummonedBy(steps, late.Select(s => s.Actor!), objects, spells);
        return [.. late.Where(s => !summoned.Contains(s.Actor!) && !IsSummonedByEffect(s) && !IsSummonedByItem(s)).Select(s =>
            $"{s.Entry} is spawned at {s.AppearedAt} ms, {(objects.GetValueOrDefault(s.Actor!)?.CreatedBySpell is > 0 and var spell ? $"by {spells.Named(spell)}{CasterOf(events, FindSpawn(s.Actor!), spell)}" : "nothing tells by whom")}: " +
            "no step of the draft summons it. Without it, its steps don't happen")];

        int FindSpawn(string guid)
        {
            for (int i = events.FirstOfPacket(objects[guid].FirstPacket); i < events.Count; ++i)
                if (events[i].Type == SniffEventType.Spawn && events[i].Guid == guid)
                    return i;
            return -1;
        }

        // (the player does that, and no script)
        bool IsSummonedByItem(SceneStep actor) => objects.GetValueOrDefault(actor.Actor!)?.CreatedBySpell is { } spell && FindSpawn(actor.Actor!) is >= 0 and var at && SummonsByPlayer.IsByItem(spell, events[at].TimeMs, events);

        // (a cast can trigger the spell which summons)
        bool IsSummonedByEffect(SceneStep actor) => steps.Any(s => s.Kind is SceneStepKind.Cast or SceneStepKind.PlayerCast && s.Time <= actor.AppearedAt && spells.SummonedBy(s.Id).Contains(actor.Entry));
    }

    /// <summary>What the player does in the middle of the scene: it goes on when the player did it, and not at a fixed time.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="actors">the guids</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="startMs">when the draft starts in the sniff</param>
    /// <param name="answered">the spells whose hits the draft knows, it tells about them on its own</param>
    public static IEnumerable<string> OfPlayer(IReadOnlyList<SniffEvent> events, IReadOnlySet<string> actors, int fromPacket, int toPacket, long startMs, IReadOnlySet<uint> answered)
    {
        var found = new List<(string What, SniffEvent Event)>();
        // (the spells of a fight are no answers to a scene)
        var fightsFrom = events.Where(e => e.Type == SniffEventType.CombatEnter && e.Packet >= fromPacket && e.Packet <= toPacket && e.Guid != null && actors.Contains(e.Guid))
            .Select(e => e.TimeMs - AnswerMs).DefaultIfEmpty(long.MaxValue).Min();
        SniffEvent? item = null;
        for (int i = events.FirstAt(startMs + SceneBuilder.SameMomentMs); i < events.Count && events[i].Packet <= toPacket; ++i)
        {
            var e = events[i];
            if (e.Type == SniffEventType.PlayerUseItem)
                item = e;
            // (nobody fights with the item of a quest)
            var isOfItem = SceneTrigger.IsSpellOfPlayer(e) && item?.Spell == e.Spell && e.TimeMs - item!.TimeMs <= SceneTrigger.MaxDelay;
            if (e.Packet >= fromPacket && !(e.Spell is { } spell && answered.Contains(spell)) && (isOfItem || !(SceneTrigger.IsSpellOfPlayer(e) && e.TimeMs >= fightsFrom)) && DescribeOfPlayer(e, actors, isOfItem) is { } what && HasAnswer(i))
                found.Add((what, e));
        }
        foreach (var same in found.GroupBy(f => f.What, f => f.Event).Take(MaxShown))
        {
            var times = string.Join(", ", same.Take(MaxShown).Select(e => $"{e.TimeMs - startMs} ms (packet {e.Packet})"));
            yield return $"{same.Key} at {times}{(same.Count() > MaxShown ? "..." : "")}, in the middle of the scene: " +
                         "if the actors wait for it, the steps after it need an event of their own, the draft plays them at a fixed time";
        }

        bool HasAnswer(int index)
        {
            for (int i = index + 1; i < events.Count && events[i].TimeMs - events[index].TimeMs <= (IsOfQuest(events[index]) ? AnswerToQuestMs : AnswerMs); ++i)
                if (events[i] is { Guid: { } guid } e && actors.Contains(guid) && SceneBuilder.IsStep(e))
                    return true;
            return false;
        }
    }

    /// <summary>So long nobody does anything when the actors wait for the player.</summary>
    private const int WaitForPlayerMs = 20_000;

    /// <summary>The player comes to a place, and only then the actors go on after a long time: the place starts the rest, and not a timer.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="steps">of the scene, in their order</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    public static IEnumerable<string> OfAreaTriggers(IReadOnlyList<SniffEvent> events, IReadOnlyList<SceneStep> steps, long startMs)
    {
        // (creatures can move their hands all the time)
        var known = steps.Where(s => s.Kind is not (SceneStepKind.Emote or SceneStepKind.Turn)).ToList();
        for (int i = 1; i < known.Count; ++i)
        {
            var (last, next) = (known[i - 1], known[i]);
            if (next.Time - last.Time < WaitForPlayerMs)
                continue;
            for (int k = events.FirstAt(startMs + next.Time - SceneTrigger.MaxDelay); k < events.Count && events[k].TimeMs <= startMs + next.Time; ++k)
                if (events[k] is { Type: SniffEventType.PlayerEnterAreatrigger, Id: { } id } e)
                {
                    yield return $"The actors do nothing for {(next.Time - last.Time).Seconds()}, then the player enters the area trigger {id} (packet {e.Packet}, {e.TimeMs - startMs} ms), and {next.Entry} goes on {(startMs + next.Time - e.TimeMs).Seconds()} later: " +
                                 $"probably the area trigger starts the rest, and the draft plays it at a fixed time. Draft the scene up to packet {e.Packet - 1}, and what comes then from packet {e.Packet} on";
                    break;
                }
        }
    }

    /// <summary>An actor which the player hits with the spell of the start, too.</summary>
    /// <param name="Actor">the guid</param>
    /// <param name="Entry">of the actor</param>
    /// <param name="Packet">of the hit</param>
    /// <param name="TimeMs">of the hit, from the start of the scene</param>
    public readonly record struct OwnStart(string Actor, uint Entry, int Packet, long TimeMs)
    {
        public string Describe(uint spell) => $"The player casts {spell} on {Entry}, too (packet {Packet}, {TimeMs} ms): it answers its own hit and does not wait for the main actor. Draft it as a scene of its own";
    }

    /// <summary>Other actors which the player hits with the spell of the start, before they do anything: they don't wait for the main one.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="steps">of the scene</param>
    /// <param name="actors">the guids, the main one first</param>
    /// <param name="trigger">what starts the scene, null = not known</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    public static IEnumerable<OwnStart> OfOwnStarts(IReadOnlyList<SniffEvent> events, IReadOnlyList<SceneStep> steps, IReadOnlyList<string> actors, SceneTrigger? trigger, long startMs)
    {
        if (trigger is not { Kind: SceneTriggerKind.UseItem, Id: var spell, HitsMainActor: true })
            yield break;
        foreach (var actor in actors.Skip(1))
            if (steps.FirstOrDefault(s => s.Actor == actor) is { } first && events.FirstOrDefault(e => SceneTrigger.IsSpellOfPlayer(e) && e.Spell == spell && e.IsOn(actor)
                    && startMs + first.Time - e.TimeMs is >= 0 and <= SceneTrigger.MaxDelay) is { } hit)
                yield return new OwnStart(actor, first.Entry, hit.Packet, hit.TimeMs - startMs);
    }

    /// <summary>A script can let the player say a line, or see one of a boss: no creature is in the packet, so the lines are no steps.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="startMs">when the draft starts in the sniff</param>
    public static IEnumerable<string> OfLinesOfPlayer(IReadOnlyList<SniffEvent> events, int fromPacket, int toPacket, long startMs)
    {
        var lines = events.Where(e => e.Packet >= fromPacket && e.Packet <= toPacket && e is { Type: SniffEventType.Chat, ObjectType: UniversalHighGuid.Player, Text.Length: > 0, ChatType: { } type }
            && Enum.IsDefined((CreatureTextType)type)).ToList();
        if (lines.Count > 0)
            yield return $"The player is the speaker of lines which only a script can say, they are not in the draft: " +
                lines.First(MaxShown, e => $"'{e.Text}' at {e.TimeMs - startMs} ms ({(CreatureTextType)e.ChatType!}, packet {e.Packet})", ", ");
    }

    private static bool IsOfQuest(SniffEvent e) => e.Type is SniffEventType.QuestAccept or SniffEventType.QuestReward;

    /// <param name="e">of the player</param>
    /// <param name="actors">the guids</param>
    /// <param name="alsoInFights">a spell counts in a fight, too</param>
    /// <returns>null = it has nothing to do with the actors</returns>
    internal static string? DescribeOfPlayer(SniffEvent e, IReadOnlySet<string> actors, bool alsoInFights = false)
    {
        if (SceneTrigger.IsSpellOfPlayer(e))
            return (alsoInFights || e.InCombat != true) && actors.Any(e.IsOn) ? $"The player casts {e.Spell} on an actor" : null;
        // (the packet does not tell who gives the quest)
        if (!(IsOfQuest(e) && e.Guid == null) && (e.Guid == null || !actors.Contains(e.Guid)) || SceneTrigger.Of(e) is not { Kind: not SceneTriggerKind.Spawn } action)
            return null;
        return char.ToUpperInvariant(action.Description[0]) + action.Description[1..];
    }

    /// <summary>Casts of which the scene has only the end: they began before its first packet.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="actors">the guids</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="spells">for the names</param>
    public static IEnumerable<string> OfCastsBefore(IReadOnlyList<SniffEvent> events, IReadOnlySet<string> actors, int fromPacket, int toPacket, IDbcSpellService spells)
    {
        var begun = new Dictionary<(string Guid, uint Spell), SniffEvent>();
        foreach (var e in events)
        {
            if (e.Packet > toPacket)
                yield break;
            if (e is not { Guid: { } guid, Spell: { } spell } || !actors.Contains(guid))
                continue;
            if (e.Type == SniffEventType.SpellCastStart)
                begun[(guid, spell)] = e;
            else if (e.Type is SniffEventType.SpellCast or SniffEventType.SpellCastFailed && begun.Remove((guid, spell), out var start) && start.Packet < fromPacket && e.Packet >= fromPacket &&
                     e.Type == SniffEventType.SpellCast && e.TimeMs - start.TimeMs is >= LongCastMs and var took && took <= (start.CastTimeMs ?? 0) + AnswerMs)
                yield return $"{e.Entry} began to cast {spells.Named(spell)} already {took} ms before packet {e.Packet}, outside of the packets of this scene: " +
                    $"a script which casts it here is {took} ms late. Begin the scene with packet {start.Packet}";
        }
    }

    private const int LongCastMs = 1000;

    /// <summary>Actors which disappear soon after the scene: the draft leaves them there.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="steps">of the scene</param>
    /// <param name="actors">the guids</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    public static IEnumerable<string> OfLaterDespawns(IReadOnlyList<SniffEvent> events, IReadOnlyList<SceneStep> steps, IReadOnlySet<string> actors, int fromPacket, int toPacket)
    {
        long? end = null;
        var used = FindUsedUp(steps);
        // (who is summoned by the scene goes with its summon)
        var came = new HashSet<string>();
        var summoned = steps.Where(s => s.Kind == SceneStepKind.Summon).Select(s => s.Id).ToHashSet();
        foreach (var e in events)
            if (e.Packet <= toPacket)
            {
                end = e.TimeMs;
                if (e is { Type: SniffEventType.Spawn, Guid: { } comes, Entry: { } entry } && e.Packet >= fromPacket && actors.Contains(comes) && !summoned.Contains(entry))
                    came.Add(comes);
            }
            else if (e.TimeMs - end > (used.Count > 0 ? UsedUpMs : came.Count > 0 ? CameForSceneMs : SoonAfterMs))
                yield break;
            // (its corpse goes)
            else if (e is { Type: SniffEventType.Death, Guid: { } dead })
                came.Remove(dead);
            else if (e is not { Type: SniffEventType.Despawn, Guid: { } guid } || !actors.Contains(guid) || steps.Any(s => s.Kind == SceneStepKind.Despawn && s.Actor == guid))
                continue;
            else if (used.Contains(guid))
                yield return DraftQuestion.Of($"{e.Entry} loses its npc flags in the scene and never gets them back: after the draft nobody can click it again. In the sniff it despawns {(e.TimeMs - end)!.Value.Seconds()} after the last packet " +
                    $"of the scene (packet {e.Packet}), and a new one comes. Add a despawn to the end, other plays can tell when");
            else if (e.TimeMs - end <= SoonAfterMs)
                yield return $"{e.Entry} despawns {e.TimeMs - end} ms after the last packet of the scene (packet {e.Packet}): it is not in the draft. " +
                    $"Take packets up to {e.Packet} when it belongs to the scene";
            else if (came.Contains(guid))
                yield return $"{e.Entry} spawned for the scene and despawns {(e.TimeMs - end)!.Value.Seconds()} after it (packet {e.Packet}), which is not in the draft. When nothing summons it for a fixed time, it needs a despawn at the end, or it stands there " +
                    $"until somebody kills it, and the scene never comes again. Take packets up to {e.Packet}, or end the script with a despawn: its respawn time repeats the scene then";
    }

    private const int SoonAfterMs = 10000;
    /// <summary>Who came for the scene can do other things before it goes.</summary>
    private const int CameForSceneMs = 300_000;
    /// <summary>What was used waits for some time until it goes.</summary>
    private const int UsedUpMs = 120_000;

    /// <summary>The guids of the actors which can't be clicked any more at the end.</summary>
    private static HashSet<string> FindUsedUp(IReadOnlyList<SceneStep> steps)
    {
        var used = new HashSet<string>();
        foreach (var step in steps)
            if (step is { Kind: SceneStepKind.RemoveNpcFlags, Actor: { } loses })
                used.Add(loses);
            else if (step is { Kind: SceneStepKind.AddNpcFlags, Actor: { } gets })
                used.Remove(gets);
        return used;
    }

    /// <summary>Other creatures of the entry which go somewhere else after the same line, or stand somewhere else: a script with one place sends all of them there.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="steps">of the scene</param>
    /// <param name="objects">all objects of the sniff by the guid</param>
    public static IEnumerable<string> OfOtherPlaces(IReadOnlyList<SniffEvent> events, IReadOnlyList<SceneStep> steps, IReadOnlyDictionary<string, SniffObjectInfo> objects)
    {
        foreach (var move in steps.Where(s => s is { Kind: SceneStepKind.Move, Actor: not null, Position: not null }).DistinctBy(s => s.Entry))
        {
            if (ScenePosition.Of(move.Position) is not { } end)
                continue;
            var line = steps.LastOrDefault(s => s.Kind == SceneStepKind.Talk && s.Entry == move.Entry && s.Time <= move.Time);
            var (lines, pause) = (line?.Texts.ToHashSet() ?? [], move.Time - (line?.Time ?? 0));
            var saidAt = new Dictionary<string, long>();
            var (others, elsewhere) = (0, 0);
            foreach (var e in events)
                if (e.Entry != move.Entry || e.Guid is not { } guid || guid == move.Actor)
                    continue;
                else if (e is { Type: SniffEventType.Chat, Text: { } text } && lines.Contains(text))
                    saidAt[guid] = e.TimeMs;
                else if (e.Type == SniffEventType.Move && saidAt.TryGetValue(guid, out var said) && Math.Abs(e.TimeMs - said - pause) <= SamePauseMs && ScenePosition.Of(e.Position) is { } place)
                {
                    saidAt.Remove(guid);
                    others++;
                    if (place.DistanceTo(end) > SamePlaceYards)
                        elsewhere++;
                }
            if (elsewhere > 0)
                yield return $"{elsewhere} of {others} other creatures {move.Entry} go to another place after the same line: " +
                    $"the place of the draft ({end}) is only right for this one. Give each spawn its own way, or let it go to a creature or an object there";
            else if (others == 0 && FarOnesOf(objects, move.Actor!) is > 0 and var far)
                yield return $"{far} other creatures {move.Entry} were seen more than {OtherPlaceYards} yards away from this one: " +
                    $"the place of the draft ({end}) is only right here. When they share the script, each spawn needs its own way, or a creature or an object to go to";
        }
    }

    private const int SamePauseMs = 1500;
    private const float SamePlaceYards = 5;
    /// <summary>Who stands so far away is another spawn, with places of its own.</summary>
    private const int OtherPlaceYards = 50;

    private static int FarOnesOf(IReadOnlyDictionary<string, SniffObjectInfo> objects, string actor) =>
        objects.GetValueOrDefault(actor) is { FirstPosition: not null } own
            ? objects.Values.Count(o => o.Entry == own.Entry && o.IsCreature && o.Map == own.Map && o.FirstPosition != null && Vector3.Distance(PositionOf(o), PositionOf(own)) > OtherPlaceYards) : 0;

    /// <summary>The places on a ship are of no use for who isn't on it.</summary>
    /// <param name="steps">of the scene</param>
    public static IEnumerable<string> OfTransports(IReadOnlyList<SceneStep> steps) => steps.Where(s => s.OnTransport).GroupBy(s => s.Entry).Select(moves =>
        $"{moves.Key} moves {moves.Count().Times()} in the coordinates of the ship or vehicle which carries it (packets {moves.ToList().First(MaxShown, m => $"{m.Packet}")}): " +
        "the script only finds these places when the creature is a passenger of that one, e.g. as a spawn on its map. One which is spawned on the map around it would fly to the middle of nowhere");

    /// <summary>A fight has no fixed times: what the actors do in one, and after somebody dies, must not wait for the steps before it.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="steps">of the scene: an attack on the player is one</param>
    /// <param name="actors">the guids</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    /// <param name="isControlled">the player sends the one of the event against its enemies</param>
    public static IEnumerable<string> OfFights(IReadOnlyList<SniffEvent> events, IReadOnlyList<SceneStep> steps, IReadOnlySet<string> actors, int fromPacket, int toPacket, long startMs, Predicate<SniffEvent> isControlled)
    {
        var inScene = events.Where(e => e.Packet >= fromPacket && e.Packet <= toPacket && e.Guid != null && actors.Contains(e.Guid) && e.Entry != null).ToList();
        var lastStep = inScene.Where(SceneBuilder.IsStep).Select(e => e.Packet).DefaultIfEmpty().Max();
        foreach (var death in inScene.Where(e => e.Type == SniffEventType.Death && e.Packet < lastStep && !steps.Any(s => s.After?.Actor == e.Guid || s.Told is { IsOwn: false } told && told.Death.Actor == e.Guid)).Take(MaxShown))
            yield return DraftQuestion.Of($"{death.Entry} dies at {death.TimeMs - startMs} ms (packet {death.Packet}): the draft goes on at a fixed time. Start what comes after it from the event of the death");
        // (what comes after a fight of the start is told by the trigger)
        foreach (var start in inScene.Where(e => e.Type == SniffEventType.CombatEnter && (!isControlled(e) || steps.Any(s => s.Actor == e.Guid && s.Time > e.TimeMs - startMs))).DistinctBy(e => e.Guid)
            .Where(e => e.TimeMs - startMs > SceneBuilder.SameMomentMs && !steps.Any(s => s.Kind == SceneStepKind.Attack && s.Actor == e.Guid)).GroupBy(e => e.Entry!.Value).Take(MaxShown))
            yield return DraftQuestion.Of($"{start.Key} begins to fight at {start.First().TimeMs - startMs} ms (packet {start.First().Packet}): " + (isControlled(start.First())
                ? "the player sends it, and the draft does what comes afterwards at a fixed time. Find out what ends the fight or answers it, e.g. a death or a hit"
                : "the draft has no step which attacks. When nobody pulls it there, let it attack its enemy, or change its faction"));
    }

    /// <summary>Who gives its flags away until somebody else is dead: when that doesn't come, nobody can use it any more.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="steps">of the scene</param>
    /// <param name="actors">their guids</param>
    /// <param name="fromPacket">the first packet</param>
    /// <param name="toPacket">the last packet</param>
    /// <param name="startMs">when the scene starts</param>
    public static IEnumerable<string> OfFlagsAfterFights(IReadOnlyList<SniffEvent> events, IReadOnlyList<SceneStep> steps, IReadOnlySet<string> actors, int fromPacket, int toPacket, long startMs) =>
        from lost in steps
        where lost is { Kind: SceneStepKind.RemoveNpcFlags, Actor: not null }
        let back = steps.FirstOrDefault(s => s.Kind == SceneStepKind.AddNpcFlags && s.Actor == lost.Actor && s.Time > lost.Time)
        where back != null
        let death = events.LastOrDefault(e => e.Type == SniffEventType.Death && e.Packet >= fromPacket && e.Packet <= toPacket && e.Guid != null && e.Guid != lost.Actor && actors.Contains(e.Guid) &&
            e.TimeMs - startMs > lost.Time && e.TimeMs - startMs <= back.Time + SceneBuilder.SameMomentMs)
        where death != null
        let isSummoned = steps.Any(s => s.Kind == SceneStepKind.Summon && s.Id == death.Entry)
        select DraftQuestion.Of($"{lost.Entry} loses its npc flags at {lost.Time} ms and gets them back at {back.Time} ms, after {death.Entry} is dead (packet {death.Packet}). When the fight is lost{(isSummoned ? "" : $", or {death.Entry} is still dead when the next player starts the scene")}, " +
            $"nobody can use {lost.Entry} any more: give the flags back when {death.Entry} evades, too{(isSummoned ? "" : $", and let {death.Entry} be there again before {lost.Entry} gets them")}");

    /// <summary>Quests which are complete in the scene, and neither a credit nor a step of the draft tells why.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="steps">of the scene</param>
    /// <param name="fromPacket">the first packet of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <param name="startMs">when the scene starts in the sniff</param>
    public static IEnumerable<string> OfCompletedQuests(IReadOnlyList<SniffEvent> events, IReadOnlyList<SceneStep> steps, int fromPacket, int toPacket, long startMs) =>
        from e in QuestCompletions.WithoutCredit(events, fromPacket, toPacket)
        where !steps.Any(s => s.Kind == SceneStepKind.CompleteQuest && s.Id == e.Quest)
        select DraftQuestion.Of($"the quest {e.Quest} is complete at {e.TimeMs - startMs} ms (packet {e.Packet}), and no credit of a kill came with it. The draft does not do it: " +
            "when neither an item nor an area of the quest explains it, a step of the scene has to complete the quest, and its template has to allow that");

    /// <summary>The actors which change how they look, e.g. to an invisible trigger: that is no step of a draft. Who becomes another creature looks like that one.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="actors">their guids</param>
    /// <param name="fromPacket">the first packet</param>
    /// <param name="toPacket">the last packet</param>
    /// <param name="startMs">when the scene starts</param>
    public static IEnumerable<string> OfLooks(IReadOnlyList<SniffEvent> events, IReadOnlySet<string> actors, int fromPacket, int toPacket, long startMs) =>
        (from e in events
        where e.Packet >= fromPacket && e.Packet <= toPacket && e.Type == SniffEventType.DisplayChanged && e.Guid != null && actors.Contains(e.Guid) && !events.BecomesAnotherAt(e)
        select $"{e.Entry} looks like display {e.Id} from {e.TimeMs - startMs} ms on (packet {e.Packet}): the draft doesn't change it, find out which aura or script does").Take(MaxShown);

    /// <summary>The actors which get on or off a vehicle: that is no step of a draft.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="actors">their guids</param>
    /// <param name="fromPacket">the first packet</param>
    /// <param name="toPacket">the last packet</param>
    /// <param name="startMs">when the scene starts</param>
    public static IEnumerable<string> OfVehicles(IReadOnlyList<SniffEvent> events, IReadOnlySet<string> actors, int fromPacket, int toPacket, long startMs) =>
        (from i in Enumerable.Range(0, events.Count)
        let e = events[i]
        where e.Packet >= fromPacket && e.Packet <= toPacket && e.Type is (SniffEventType.VehicleEnter or SniffEventType.VehicleExit) && e.Guid != null && actors.Contains(e.Guid)
            && !(e.Type == SniffEventType.VehicleExit && IsGoneSoon(events, i))
        select $"{e.Entry} {(e.Type == SniffEventType.VehicleEnter ? "gets on a vehicle" : "leaves its vehicle")} at {e.TimeMs - startMs} ms (packet {e.Packet}): " +
            "the draft doesn't do it, find out which spell or script does").Take(MaxShown);

    /// <summary>Who disappears leaves its vehicle first, the server does that.</summary>
    private static bool IsGoneSoon(IReadOnlyList<SniffEvent> events, int at)
    {
        for (int i = at + 1; i < events.Count && events[i].TimeMs - events[at].TimeMs <= GoneMs; ++i)
            if (events[i].Type == SniffEventType.Despawn && events[i].Guid == events[at].Guid)
                return true;
        return false;
    }

    /// <summary>What carries the actors, and is no actor: without its way they stay where they are.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="objects">all of the sniff by the guid</param>
    /// <param name="actors">the guids</param>
    /// <param name="fromPacket">the first packet</param>
    /// <param name="toPacket">the last packet</param>
    /// <param name="startMs">when the scene starts</param>
    public static IEnumerable<string> OfCarriers(IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects,
        IReadOnlySet<string> actors, int fromPacket, int toPacket, long startMs) =>
        SceneCarrier.Find(events, objects, actors, fromPacket, toPacket).Take(MaxShown).Select(c => DraftQuestion.Of($"{c.FirstMove.Entry} ({c.FirstMove.Guid}) carries {c.Rider} and sets off at " +
            $"{c.FirstMove.TimeMs - startMs} ms (packet {c.FirstMove.Packet}), but it is no actor: the draft doesn't move it. Add it to the actors, or check that it has a path"));
}
