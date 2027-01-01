using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors.ActionReaction;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>Finds the talks of creatures outside of combat in the events of a sniff, who takes part in them and what starts them.</summary>
public static class SceneFinder
{
    /// <summary>A longer silence ends the scene.</summary>
    private const int MaxPause = 20000;
    /// <summary>What the actors do that long before the first line and after the last one belongs to the scene.</summary>
    private const int Margin = 8000;
    /// <summary>The last line is often a long one: they wait until everybody has read it.</summary>
    private const int LastLineMs = 12000;
    /// <summary>The scene goes on after the last line as long as the actors do something new, but no longer than that.</summary>
    private const int LongestEnding = 30000;
    /// <summary>Who comes into the world and speaks first so soon afterwards does all of it because it was summoned.</summary>
    private const int AfterSpawnMs = 15000;
    /// <summary>What an actor did that long before the scene it does anyway.</summary>
    private const int HabitTime = 120000;
    private const float MaxDistance = 60;
    /// <summary>After such a pause other creatures which don't speak to the ones before have a talk of their own.</summary>
    private const int NewTalkPause = 12000;

    /// <param name="events">of the sniff</param>
    /// <param name="objects">of the sniff</param>
    /// <param name="sniff">its index, for the result</param>
    /// <param name="related">of the sniff, null = made of the events</param>
    public static List<SeenScene> Find(IReadOnlyList<SniffEvent> events, IEnumerable<SniffObjectInfo> objects, int sniff, RelatedSceneFinder? related = null)
    {
        var all = objects.ToList();
        var creatures = all.Where(o => o.IsCreature).DistinctBy(o => o.Guid).ToDictionary(o => o.Guid);
        related ??= new RelatedSceneFinder(events, all, null);
        var result = new List<SeenScene>();
        var atPlaces = LinesAtPlaces(events);
        var chats = new OwnChats(events);
        var talks = TalksOf(events, all).SelectMany(SplitTalks).SelectMany(talk => chats.Split(talk, creatures.ContainsKey)).SelectMany(talk => SplitAnswers(talk, creatures)).SelectMany(SplitPlays).SelectMany(talk => SplitAtQuests(talk, events)).SelectMany(talk => SplitAtPlaces(talk, events)).ToList();
        // (a companion of the player goes with it all the time)
        var escorts = SceneEscort.Of(events).Where(e => creatures.TryGetValue(e.Guid, out var walker) && !walker.SummonedByPlayer).ToList();
        foreach (var (lines, escort) in WithEscorts(talks, escorts))
            // the same line again and again is not a talk, one line is only a scene when it is clear what starts it
            if (escort != null || lines.Select(l => l.Text).Distinct().Count() >= 2 || IsOneAnswer(lines, events) || lines is [var one] && (atPlaces.Contains(one.Packet) || VictimOf(one, events, creatures) != null))
                result.Add(SceneOf(lines, events, creatures, related, sniff, escort));
        return result;
    }

    /// <summary>What is said on the way belongs to the escort, however long the creature was silent before.</summary>
    private static IEnumerable<(List<SniffEvent> Lines, SceneEscort? Escort)> WithEscorts(List<List<SniffEvent>> talks, IReadOnlyList<SceneEscort> escorts)
    {
        var ofEscort = new Dictionary<SceneEscort, List<SniffEvent>>();
        foreach (var talk in talks)
        {
            if (escorts.FirstOrDefault(e => talk.Any(l => l.Guid == e.Guid && l.Packet >= e.StartPacket && l.Packet <= e.EndPacket)) is not { } escort)
                yield return (talk, null);
            else if (ofEscort.TryGetValue(escort, out var lines))
                lines.AddRange(talk);
            else
                ofEscort[escort] = [.. talk];
        }
        foreach (var (escort, lines) in ofEscort)
            yield return ([.. lines.OrderBy(l => l.Packet)], escort);
    }

    /// <summary>Lines said near each other without a long pause.</summary>
    private sealed class Talk(int? map)
    {
        public List<SniffEvent> Lines { get; } = [];
        /// <summary>Where the last line was said.</summary>
        public Vector3 At { get; private set; }

        public void Add(SniffEvent line, Vector3 at)
        {
            Lines.Add(line);
            At = at;
        }

        public bool IsNear(SniffEvent line, Vector3 at) => map == line.Map && Vector3.Distance(At, at) < MaxDistance;
        /// <summary>The speaker takes part, wherever it is: nobody tells where the passengers of a vehicle are.</summary>
        /// <param name="line">the next one</param>
        /// <param name="isToCreature">it is said to a creature</param>
        public bool IsOf(SniffEvent line, bool isToCreature) =>
            map == line.Map && Lines.Any(l => l.Guid == line.Guid || l.Target == line.Guid || isToCreature && (l.Guid == line.Target || l.Target == line.Target));
        public bool IsRecent(long timeMs) => timeMs - Lines[^1].TimeMs <= MaxPause;
    }

    /// <summary>Where a creature is, or on which way: who sets off and speaks is still near the others.</summary>
    private readonly record struct Whereabouts(Vector3 From, Vector3 To, long StartMs, uint DurationMs)
    {
        public static Whereabouts At(Vector3 place) => new(place, place, 0, 0);

        public Vector3 When(long timeMs) => timeMs - StartMs >= DurationMs ? To : Vector3.Lerp(From, To, (timeMs - StartMs) / (float)DurationMs);
    }

    /// <summary>The lines outside of fights, put together by place and time.</summary>
    private static List<List<SniffEvent>> TalksOf(IReadOnlyList<SniffEvent> events, IReadOnlyCollection<SniffObjectInfo> objects)
    {
        var creatures = objects.Where(o => o.IsCreature).Select(o => o.Guid).ToHashSet();
        var fights = new FightTimes(events, objects);
        var positions = objects.Where(o => o.FirstPosition != null).GroupBy(o => o.Guid).ToDictionary(g => g.Key, g => Whereabouts.At(ToVector(g.First().FirstPosition!)));
        var open = new List<Talk>();
        var done = new List<List<SniffEvent>>();
        var gone = new HashSet<string>();
        foreach (var e in events)
        {
            if (e.Guid == null)
                continue;
            if (e is not { Type: SniffEventType.Chat, Text.Length: > 0, Entry: > 0, IsOfCreature: true } || IsOfFight(e))
            {
                if (e.Type is SniffEventType.Move or SniffEventType.Jump && e.Position is { } position)
                    positions[e.Guid] = new Whereabouts(e.From is { } start ? ToVector(start) : ToVector(position), ToVector(position), e.TimeMs, e.DurationMs ?? 0);
                else if (e.Type == SniffEventType.Despawn)
                    gone.Add(e.Guid);
                else if (e.Type is SniffEventType.Spawn or SniffEventType.InRange)
                    gone.Remove(e.Guid);
                continue;
            }
            for (int i = open.Count - 1; i >= 0; --i)
                // when all who spoke are gone, somebody new plays the next scene, or the same one again
                if (!open[i].IsRecent(e.TimeMs) || open[i].Lines.All(l => gone.Contains(l.Guid!)))
                {
                    done.Add(open[i].Lines);
                    open.RemoveAt(i);
                }
            var at = positions.GetValueOrDefault(e.Guid).When(e.TimeMs);
            if (open.Find(t => t.IsOf(e, e.Target is { } target && creatures.Contains(target)) || t.IsNear(e, at)) is not { } talk)
                open.Add(talk = new Talk(e.Map));
            talk.Add(e, at);
        }
        done.AddRange(open.Select(o => o.Lines));
        return done;

        // (what the player has selected can also begin the fight, or kill it)
        bool IsOfFight(SniffEvent line) => fights.Of(line.Guid!).Any(f => f.Has(line.TimeMs) && !(f.EndMs <= line.TimeMs && !f.IsDeath && IsInTalk(line))) &&
                                           !IsAnswer(line, events, OfGossip);

        // it spoke before the fight, or during it to others, and goes on now
        bool IsInTalk(SniffEvent line) => open.Any(o => o.Lines[^1].Guid == line.Guid && o.IsRecent(line.TimeMs));
    }

    /// <summary>What the speakers and their listeners do around the lines, and what starts it.</summary>
    private static SeenScene SceneOf(List<SniffEvent> lines, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> creatures, RelatedSceneFinder related, int sniff, SceneEscort? escort)
    {
        var actors = lines.Select(l => l.Guid!).ToHashSet();
        long start = lines[0].TimeMs, end = lines[^1].TimeMs;
        var listeners = ListenersOf(events, lines, creatures);
        if (lines is [var only] && VictimOf(only, events, creatures) is { } victim && !listeners.Contains(victim))
            listeners.Add(victim);
        actors.UnionWith(listeners);
        int from = lines[0].Packet, to = lines[^1].Packet;
        var summons = SceneSummons.Find(related, events, creatures, actors, lines[0], end + Margin);
        if (summons.Count > 0)
            from = Math.Min(from, summons[0].Packet);
        actors.UnionWith(summons.Select(s => s.Guid!));
        // events are in the order of time
        for (int i = events.FirstAt(start - Margin); i < events.Count && events[i].TimeMs <= end + Margin; ++i)
        {
            var e = events[i];
            if (e.Guid == null || !actors.Contains(e.Guid) || !IsActing(e.Type))
                continue;
            // what comes before or after another talk of theirs belongs to that one
            if (e is { Type: SniffEventType.Chat, Text.Length: > 0 } && (e.Packet < lines[0].Packet || e.Packet > lines[^1].Packet))
            {
                if (e.Packet > lines[^1].Packet)
                    break;
                from = lines[0].Packet;
                continue;
            }
            from = Math.Min(from, e.Packet);
            to = Math.Max(to, e.Packet);
        }
        to = Math.Max(to, Math.Max(EndOf(events, actors, start, end), escort?.EndPacket ?? 0));
        // it can set off without a word
        if (escort != null && FirstStepOf(escort, events) is { } setsOff && setsOff.Packet < from)
            (start, from) = (setsOff.TimeMs, setsOff.Packet);
        var trigger = SceneTrigger.Find(events, escort?.Guid ?? lines[0].Guid!, actors, start);
        // (others can come later, the first speaker calls them)
        if (escort == null && (trigger == null || trigger.Kind == SceneTriggerKind.Spawn && trigger.Guid != lines[0].Guid) && SpawnOfSpeaker(lines[0], events) is { } spawn)
            trigger = SceneTrigger.Of(spawn);
        // all what they do since then, e.g. the gossip flag is removed at once
        if (trigger != null)
            for (int i = events.FirstAt(trigger.TimeMs); i < events.Count && events[i].Packet < from; ++i)
                if (events[i] is { Guid: { } guid } e && actors.Contains(guid) && SceneBuilder.IsStep(e))
                    from = e.Packet;
        var carriers = SceneCarrier.Find(events, creatures, actors, from, to).Select(c => c.FirstMove.Guid!).ToList();
        // (it still brings them somewhere)
        List<string> carrying = [.. carriers, .. actors.Select(a => creatures.GetValueOrDefault(a)?.RidesOn is { } on ? on.ToHexString() : null).OfType<string>().Where(actors.Contains)];
        if (carrying.Count > 0)
            to = Math.Max(to, EndOf(events, actors, start, end, carrying));
        return new SeenScene
        {
            Sniff = sniff, Lines = lines, FromPacket = from, ToPacket = to, StartMs = start, Trigger = trigger, Escort = escort, Listeners = listeners, Summons = [.. summons.Select(s => s.Guid!)],
            Carriers = carriers
        };
    }

    /// <returns>null = it was there before, or fights since then</returns>
    private static SniffEvent? SpawnOfSpeaker(SniffEvent line, IReadOnlyList<SniffEvent> events)
    {
        SniffEvent? spawn = null;
        for (int i = events.FirstAt(line.TimeMs - AfterSpawnMs); i < events.Count && events[i].Packet < line.Packet; ++i)
            if (events[i].Guid == line.Guid)
                spawn = events[i].Type switch { SniffEventType.Spawn => events[i], SniffEventType.CombatEnter => null, _ => spawn };
        return spawn;
    }

    /// <summary>From the spell to the death which it causes.</summary>
    private const int KillMs = 500;

    /// <summary>It says something and kills another creature with a spell, without a fight: an execution or a sacrifice.</summary>
    /// <returns>the guid of that creature, null = there is none</returns>
    private static string? VictimOf(SniffEvent line, IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> creatures)
    {
        SniffEvent? kill = null;
        for (int i = events.FirstAt(line.TimeMs); i < events.Count && events[i].TimeMs <= line.TimeMs + Margin + KillMs; ++i)
            switch (events[i])
            {
                case { Type: SniffEventType.CombatEnter } fight when fight.Guid == line.Guid:
                    return null;
                case { Type: SniffEventType.SpellCast, InCombat: not true } cast when cast.Guid == line.Guid && cast.TimeMs <= line.TimeMs + Margin:
                    kill = cast;
                    break;
                case { Type: SniffEventType.Death, Guid: { } dead } death when dead != line.Guid && creatures.ContainsKey(dead) && death.TimeMs - kill?.TimeMs <= KillMs && kill!.IsOn(dead):
                    return dead;
            }
        return null;
    }

    private static SniffEvent? FirstStepOf(SceneEscort escort, IReadOnlyList<SniffEvent> events)
    {
        for (int i = events.FirstAt(escort.StartMs); i < events.Count && events[i].Packet <= escort.EndPacket; ++i)
            if (events[i] is var e && e.Packet > escort.StartPacket && e.Guid == escort.Guid && SceneBuilder.IsStep(e))
                return e;
        return null;
    }

    /// <summary>The creatures which somebody speaks to, when they do more during the talk than walk. A corpse or an enemy is none.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="lines">of the talk</param>
    /// <param name="creatures">all of the sniff by the guid</param>
    private static List<string> ListenersOf(IReadOnlyList<SniffEvent> events, List<SniffEvent> lines, IReadOnlyDictionary<string, SniffObjectInfo> creatures)
    {
        var listeners = lines.Select(l => l.Target).OfType<string>().Where(t => creatures.TryGetValue(t, out var listener) && lines.All(l => l.Entry != listener.Entry)).Distinct().ToList();
        if (listeners.Count == 0)
            return listeners;
        var active = new HashSet<string>();
        for (int i = events.FirstAt(lines[0].TimeMs); i < events.Count && events[i].TimeMs <= lines[^1].TimeMs + Margin; ++i)
            if (events[i] is { Guid: { } guid } e && IsActing(e.Type) && e.Type is not (SniffEventType.Move or SniffEventType.Turn))
                active.Add(guid);
        listeners.RemoveAll(l => !active.Contains(l));
        if (listeners.Count > 0)
            foreach (var e in events)
                if (e.TimeMs > lines[^1].TimeMs)
                    break;
                else if (e.Type is SniffEventType.Death or SniffEventType.CombatEnter && e.Guid != null)
                    listeners.Remove(e.Guid);
        return listeners;
    }

    /// <param name="events">of the sniff</param>
    /// <param name="actors">the guids</param>
    /// <param name="start">of the scene</param>
    /// <param name="lastLine">when it is said</param>
    /// <param name="carriers">guids of what the actors sit on, each of its ways counts. null = nothing</param>
    /// <returns>the packet of the last new thing which the actors do after the last line, without a longer pause</returns>
    private static int EndOf(IReadOnlyList<SniffEvent> events, IReadOnlySet<string> actors, long start, long lastLine, IReadOnlyCollection<string>? carriers = null)
    {
        var habits = new HashSet<ActorHabit<string>>();
        int i = events.FirstAt(start - HabitTime);
        for (; i < events.Count && events[i].TimeMs < start; ++i)
            if (events[i] is { Guid: { } guid } before && actors.Contains(guid) && IsActing(before.Type))
                habits.Add(ActorHabit.Of(guid, before));

        var (last, packet) = (lastLine, 0);
        for (i = events.FirstAt(lastLine); i < events.Count && events[i].TimeMs <= Math.Min(last + (last == lastLine ? LastLineMs : Margin), lastLine + LongestEnding); ++i)
        {
            if (events[i] is not { Guid: { } guid } e)
                continue;
            if (carriers?.Contains(guid) == true && e.Type is SniffEventType.Move or SniffEventType.MoveRandom or SniffEventType.Despawn)
                (last, packet) = (e.TimeMs, e.Packet);
            if (!actors.Contains(guid))
                continue;
            // a fight or the next talk is something else
            if (e.Type == SniffEventType.CombatEnter || e.Type == SniffEventType.Chat && e.TimeMs > lastLine)
                break;
            if (IsActing(e.Type) && !habits.Contains(ActorHabit.Of(guid, e)))
                (last, packet) = (e.TimeMs, e.Packet);
        }
        return packet;
    }

    /// <summary>Creatures close to each other can have talks which have nothing to do with each other.</summary>
    private static IEnumerable<List<SniffEvent>> SplitTalks(List<SniffEvent> lines)
    {
        var first = 0;
        for (int i = 1; i < lines.Count; ++i)
        {
            if (lines[i].TimeMs - lines[i - 1].TimeMs < NewTalkPause)
                continue;
            var before = lines[first..i];
            var after = lines[i..];
            var speakers = before.Select(l => l.Guid).ToHashSet();
            if (after.Any(l => speakers.Contains(l.Guid) || speakers.Contains(l.Target)) || before.Any(l => l.Target != null && after.Any(a => a.Guid == l.Target)))
                continue;
            yield return before;
            first = i;
        }
        yield return lines[first..];
    }

    /// <summary>Shopkeepers next to each other, each speaks to another player: that is no talk of theirs. Nor are the lines of several of one entry.</summary>
    private static IEnumerable<List<SniffEvent>> SplitAnswers(List<SniffEvent> lines, IReadOnlyDictionary<string, SniffObjectInfo> creatures)
    {
        var speakers = lines.GroupBy(l => l.Guid).Select(l => l.ToList()).ToList();
        var players = speakers.Where(own => own[0].Target is { } player && !creatures.ContainsKey(player) && own.TrueForAll(l => l.Target == player)).Select(own => own[0].Target).Distinct();
        return speakers.Count > 1 && players.Count() == speakers.Count || AreAlone(speakers) ? speakers : [lines];
    }

    /// <summary>Two of an entry can talk to each other.</summary>
    private const int FewestAlone = 3;

    /// <summary>Several of one entry which speak to nobody of them, and have more than one line on their own: each does what the script of the entry tells, e.g. after its own rescue.</summary>
    private static bool AreAlone(List<List<SniffEvent>> speakers) => speakers.Count >= FewestAlone && speakers.Exists(own => own.Count > 1) &&
        speakers.TrueForAll(own => own.TrueForAll(l => l.Entry == speakers[0][0].Entry && !speakers.Exists(other => other[0].Guid == l.Target)));

    /// <summary>The talk begins again with its first two lines: for the next player, or somebody came back.</summary>
    private static IEnumerable<List<SniffEvent>> SplitPlays(List<SniffEvent> lines)
    {
        var first = 0;
        for (int i = 2; i + 1 < lines.Count; ++i)
        {
            if (i - first < 2 || SceneText.Same(lines[i].Text, lines[i + 1].Text) || !IsSameLine(lines[i], lines[first]) || !IsSameLine(lines[i + 1], lines[first + 1]))
                continue;
            yield return lines[first..i];
            first = i;
        }
        yield return lines[first..];
    }

    /// <summary>Who speaks right after the player took or finished its quest does it because of that: what was said before is another scene.</summary>
    private static IEnumerable<List<SniffEvent>> SplitAtQuests(List<SniffEvent> lines, IReadOnlyList<SniffEvent> events)
    {
        var first = 0;
        for (int i = 1; i < lines.Count; ++i)
            if (IsAnswer(lines[i], events, OfQuest, lines[i - 1].TimeMs) && !IsBusyWithScene(lines[i - 1], lines[i], events))
            {
                yield return lines[first..i];
                first = i;
            }
        yield return lines[first..];
    }

    /// <summary>So fast the server answers to a player who comes to a place.</summary>
    private const int AnswerMs = 1000;

    /// <summary>On its way the player comes from place to place, and at each of them somebody says one line: nothing plays them one after the other.</summary>
    private static IEnumerable<List<SniffEvent>> SplitAtPlaces(List<SniffEvent> lines, IReadOnlyList<SniffEvent> events)
    {
        var places = lines.Select(l => PlaceBefore(l, events)).ToList();
        return lines.Count > 1 && !places.Contains(null) && places.Distinct().Count() == lines.Count ? lines.Select(l => new List<SniffEvent> { l }) : [lines];
    }

    /// <returns>the areatrigger into which the player came right before the line</returns>
    private static uint? PlaceBefore(SniffEvent line, IReadOnlyList<SniffEvent> events)
    {
        uint? place = null;
        for (int i = events.FirstAt(line.TimeMs - AnswerMs); i < events.Count && events[i].Packet < line.Packet; ++i)
            if (events[i].Type == SniffEventType.PlayerEnterAreatrigger)
                place = events[i].Id;
        return place;
    }

    /// <summary>The packets of the lines of creatures which speak at several places, at each of them another line, and that one nowhere else: once is chance.</summary>
    private static HashSet<int> LinesAtPlaces(IReadOnlyList<SniffEvent> events) =>
        [.. events.Where(e => e is { Type: SniffEventType.Chat, Text.Length: > 0, Entry: not null, IsOfCreature: true })
            .GroupBy(e => (e.Entry, e.Text), e => (e.Packet, Place: PlaceBefore(e, events)))
            .Where(line => line.First().Place != null && line.Select(l => l.Place).Distinct().Count() == 1)
            .GroupBy(line => line.Key.Entry).Where(speaker => speaker.Select(line => line.First().Place).Distinct().Count() > 1)
            .SelectMany(speaker => speaker.SelectMany(line => line)).Select(l => l.Packet)];

    /// <summary>The player takes the next quest while the creature still casts what it began before, or still plays what it began: the line
    /// goes on with that scene.</summary>
    private static bool IsBusyWithScene(SniffEvent last, SniffEvent line, IReadOnlyList<SniffEvent> events)
    {
        uint? begun = null;
        bool hasQuest = false, isPlaying = false;
        for (int i = events.FirstAt(last.TimeMs); i < events.Count && events[i].Packet < line.Packet; ++i)
            switch (events[i])
            {
                case { Type: SniffEventType.QuestAccept or SniffEventType.QuestReward } quest when quest.TimeMs > last.TimeMs:
                    if (isPlaying)
                        return true;
                    hasQuest = true;
                    break;
                case { Type: SniffEventType.EmoteState, Id: var state } pose when pose.Guid == line.Guid && pose.Packet > last.Packet:
                    isPlaying = state > 0;
                    break;
                case { Type: SniffEventType.SpellCastStart, Spell: { } spell } start when !hasQuest && start.Guid == line.Guid && start.Packet > last.Packet:
                    begun = spell;
                    break;
                case { Type: SniffEventType.SpellCast } end when end.Guid == line.Guid && end.Spell == begun:
                    if (hasQuest)
                        return true;
                    begun = null;
                    break;
            }
        return false;
    }

    /// <summary>The creature says it every time right after the player took or finished its quest, selected an option, or walked into an area trigger, and at no other time.</summary>
    private static bool IsOneAnswer(List<SniffEvent> lines, IReadOnlyList<SniffEvent> events) =>
        lines is [var line] && (IsAnswer(line, events, OfQuestOrGossip) && IsOnly(line, events, e => IsAnswer(e, events, OfQuestOrGossip)) || IsWarning(line, events) && IsOnly(line, events, e => IsWarning(e, events)));

    /// <summary>(words which others say as well are no answer to what the player did)</summary>
    private static bool IsOnly(SniffEvent line, IReadOnlyList<SniffEvent> events, Predicate<SniffEvent> isAnswer) =>
        events.All(e => e.Type != SniffEventType.Chat || e.Text != line.Text || e.Entry == line.Entry && (e.Target != line.Target || isAnswer(e)));

    /// <summary>In milliseconds: who waits longer for an area trigger speaks by chance.</summary>
    private const int AtOnceMs = 1000;

    /// <summary>The player walked into an area trigger, and the creature speaks to somebody at once.</summary>
    private static bool IsWarning(SniffEvent line, IReadOnlyList<SniffEvent> events)
    {
        if (line.Target == null || line.Target == line.Guid)
            return false;
        for (int i = events.FirstAt(line.TimeMs - AtOnceMs); i < events.Count && events[i].TimeMs <= line.TimeMs; ++i)
            if (events[i].Type == SniffEventType.PlayerEnterAreatrigger)
                return true;
        return false;
    }

    private static readonly SniffEventType[] OfQuest = [SniffEventType.QuestAccept, SniffEventType.QuestReward];
    private static readonly SniffEventType[] OfGossip = [SniffEventType.GossipSelect];
    private static readonly SniffEventType[] OfQuestOrGossip = [.. OfQuest, .. OfGossip];

    /// <param name="line">of a creature</param>
    /// <param name="events">of the sniff</param>
    /// <param name="deeds">of the player, with the creature</param>
    /// <param name="afterMs">the player does it later than that: an answer can come one packet before the deed, at the same time</param>
    private static bool IsAnswer(SniffEvent line, IReadOnlyList<SniffEvent> events, SniffEventType[] deeds, long afterMs = long.MinValue)
    {
        for (int i = events.FirstAt(line.TimeMs - SceneTrigger.MaxDelay); i < events.Count && events[i].TimeMs <= line.TimeMs; ++i)
            if (events[i] is var deed && deed.TimeMs > afterMs && deed.Guid == line.Guid && deeds.Contains(deed.Type))
                return true;
        return false;
    }

    private static bool IsSameLine(SniffEvent a, SniffEvent b) => a.Guid == b.Guid && a.Text == b.Text;

    private static Vector3 ToVector(float[] p) => new(p[0], p[1], p[2]);

    private static bool IsActing(SniffEventType type) => type is SniffEventType.Chat or SniffEventType.Emote or SniffEventType.Move or SniffEventType.Turn or SniffEventType.Jump or
        SniffEventType.SpellCast or SniffEventType.SpellCastStart or SniffEventType.StandState or SniffEventType.EmoteState or SniffEventType.Despawn;
}
