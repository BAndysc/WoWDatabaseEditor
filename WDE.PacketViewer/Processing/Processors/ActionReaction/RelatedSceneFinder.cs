using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;
using WDE.Common.Utils;

namespace WDE.PacketViewer.Processing.Processors.ActionReaction;

/// <summary>What belongs to the scene of a packet.</summary>
public sealed class RelatedScene
{
    public required int FromPacket { get; init; }
    public required int ToPacket { get; init; }
    /// <summary>The creatures and objects which take part, as the events name them.</summary>
    public required IReadOnlyCollection<string> Actors { get; init; }
    /// <summary>What the player does in it and what happens to nobody (phases, quest updates): the player is no actor,
    /// all its packets of that time would be shown.</summary>
    public required IReadOnlyCollection<int> Packets { get; init; }
    /// <summary>The action of the player right before it, null = none.</summary>
    public int? TriggerPacket { get; init; }
}

public enum RelatedSceneFailure
{
    None,
    /// <summary>The packet is not about a creature or an object and it is no known action of the player.</summary>
    NothingToStartFrom,
    /// <summary>The player did something, and no creature reacted.</summary>
    NothingFollows,
    /// <summary>The creature does nothing else around that time, and nobody reacts.</summary>
    NothingAround
}

/// <summary>
/// Finds the scene of a packet in the indexed events of a sniff: who acts together (who talks to, casts at, summons
/// or rides whom, who appears or speaks next to them) and from when to when, growing both until nothing changes, so
/// every packet of a scene leads to the same scene. Creatures which only stand, walk around or repeat what they do
/// all the time are left out.
/// </summary>
public sealed class RelatedSceneFinder
{
    /// <summary>A longer silence of all the actors ends the scene.</summary>
    public const int MaxPause = 20000;
    /// <summary>Between two lines of a talk there can be more: something else is shown meanwhile.</summary>
    public const int MaxPauseOfTalk = 60000;
    /// <summary>What an action of the player starts comes that soon after it.</summary>
    public const int TriggerDelay = 5000;
    /// <summary>Before and after the packet.</summary>
    public const int MaxLength = 600000;
    /// <summary>A summon which lives longer follows the player around, its life is not the scene.</summary>
    private const int MaxLife = 300000;
    private const int MaxActors = 80;
    /// <summary>A spell which hits more is an area spell, and who it hits are bystanders.</summary>
    private const int MaxHits = 5;
    /// <summary>The same thing done that many times outside of fights is what the creature always does.</summary>
    private const int HabitCount = 4;
    /// <summary>And that many times by the creatures of its entry: what they all do.</summary>
    private const int EntryHabitCount = 12;
    private const float TalkDistance = 50;
    private const float SpawnDistance = 40;
    private const float SamePlace = 4;
    private const int InitialAurasMs = 500;
    /// <summary>A helper comes and goes that close to what it is there for.</summary>
    private const int SameMomentMs = 1000;
    private const float HelperDistance = 40;
    private const float UsedObjectDistance = 30;
    /// <summary>A cage is around the prisoner, a door is right before who leaves.</summary>
    private const float ChangedObjectDistance = 6;
    /// <summary>What happened together only once can be a coincidence.</summary>
    private const int TogetherCount = 2;
    /// <summary>What an object which the player uses makes the player cast.</summary>
    private const int UseDelay = 1000;
    /// <summary>So many creatures of one entry which stand there say the same: a crowd, whoever is near.</summary>
    private const int CrowdCount = 3;
    /// <summary>So many of one entry do the same at once: they got an order.</summary>
    private const int UnisonCount = 3;
    private const int UnisonMs = 300;
    /// <summary>An order is obeyed that soon.</summary>
    private const int OrderDelay = 3000;
    /// <summary>A line this close to a fight or a death is the one of the fight.</summary>
    private const int CombatLineTime = 3000;

    private readonly IReadOnlyList<SniffEvent> events;
    private readonly Func<int, long> timeOfEvent;
    private readonly Dictionary<string, SniffObjectInfo> objects = new();
    private readonly Dictionary<string, List<int>> eventsOf = new();
    private readonly Dictionary<(string guid, SniffEventType type, uint id), bool> habits = new();
    private readonly Dictionary<(uint entry, SniffEventType type, uint id), int> timesOfEntry = new();
    private readonly Dictionary<(uint entry, bool speaks, uint line), HashSet<string>> crowds = new();
    /// <summary>Who says a line, and when.</summary>
    private readonly Dictionary<(uint entry, uint line), List<int>> speakers = new();
    /// <summary>When the ones of an entry did it.</summary>
    private readonly Dictionary<ActOfEntry, List<long>> timesOfAct = new();
    private readonly Dictionary<(ActOfEntry one, ActOfEntry other), bool> togetherWith = new();
    private readonly Dictionary<string, Life> helpers = new();
    private readonly Dictionary<uint, List<Life>> helpersOfEntry = new();
    private readonly Dictionary<(uint helper, uint other), bool> companions = new();
    /// <summary>What is known at the moment of an event.</summary>
    /// <param name="InFight">also right before and after one</param>
    /// <param name="LastPlace">which one of the events of the object told its place last, -1 = none</param>
    private readonly record struct State(bool InFight, int LastPlace);
    private readonly State[] states;
    /// <summary>The events which several of one entry do at the same moment.</summary>
    private readonly HashSet<int> unisons = new();
    /// <summary>When the player took or finished a quest and who gave it answered with a line: what was before is another scene.</summary>
    private readonly Dictionary<string, List<long>> beginnings = new();
    private readonly string? player;
    private readonly IReadOnlyList<(long time, Vector3 at)> playerPath;

    private static readonly ConditionalWeakTable<SniffEventCollector, RelatedSceneFinder> OfSniffs = new();

    /// <summary>The one of a sniff which is collected completely, made once. (it doesn't know where the player was)</summary>
    public static RelatedSceneFinder Of(SniffEventCollector sniff) => OfSniffs.GetValue(sniff, static s =>
    {
        string? player = null;
        if (s.PlayerGuid is { } guid)
            player = guid.ToHexString();
        return new RelatedSceneFinder(s.Events, s.Objects.Values, player);
    });

    /// <summary>The events in the order of the packets and of time; where the player was in the order of time, null = unknown.</summary>
    public RelatedSceneFinder(IReadOnlyList<SniffEvent> events, IEnumerable<SniffObjectInfo> objects, string? player,
        IReadOnlyList<(long time, Vector3 at)>? playerPath = null)
    {
        this.events = events;
        timeOfEvent = index => events[index].TimeMs;
        this.player = player;
        this.playerPath = playerPath ?? Array.Empty<(long, Vector3)>();
        foreach (var info in objects)
            this.objects[info.Guid] = info;
        for (int i = 0; i < events.Count; ++i)
        {
            var e = events[i];
            if (e.Guid is not { } guid || guid == player)
                continue;
            if (!eventsOf.TryGetValue(guid, out var own))
                own = eventsOf[guid] = new List<int>();
            own.Add(i);
            if (e is { Type: SniffEventType.Chat, Entry: { } speaker })
            {
                if (!speakers.TryGetValue((speaker, IdOf(e)), out var said))
                    speakers[(speaker, IdOf(e))] = said = new List<int>();
                said.Add(i);
            }
            if (e.Entry != null && (IsOrder(e.Type) || IsAnswer(e)))
                AddTime(ActOfEntry.Of(e), e.TimeMs);
            // (each play of a scene can summon its own actors)
            if (IsHeardOrSeen(e.Type) && e.Entry is { } kind && this.objects.TryGetValue(guid, out var stands) && !stands.Spawned)
            {
                if (!crowds.TryGetValue(CrowdOf(kind, e), out var who))
                    crowds[CrowdOf(kind, e)] = who = new HashSet<string>();
                who.Add(guid);
            }
            if (e.Entry is { } entry && CanBeHabit(e.Type) && e.Type != SniffEventType.Move)
            {
                var key = (entry, e.Type, IdOf(e));
                timesOfEntry[key] = timesOfEntry.GetValueOrDefault(key) + 1;
            }
        }
        states = new State[events.Count];
        foreach (var own in eventsOf.Values)
            FindStates(own);
        FindHelpers();
        FindUnisons();
        FindBeginnings();
    }

    /// <summary>Who does it next to a scene can belong to it.</summary>
    private static bool IsHeardOrSeen(SniffEventType type) => type is SniffEventType.Chat or SniffEventType.GameobjectState or SniffEventType.GameobjectCustomAnim or SniffEventType.GameobjectAnimKit;

    private static (uint entry, bool speaks, uint line) CrowdOf(uint entry, SniffEvent e) => e.Type == SniffEventType.Chat ? (entry, true, IdOf(e)) : (entry, false, 0);

    private bool IsOfCrowd(SniffEvent e) => e.Entry is { } entry && crowds.TryGetValue(CrowdOf(entry, e), out var who) && who.Count >= CrowdCount;

    private void FindBeginnings()
    {
        foreach (var (guid, own) in eventsOf)
            for (int k = 0; k < own.Count; ++k)
            {
                var e = events[own[k]];
                if (e.Type is not (SniffEventType.QuestAccept or SniffEventType.QuestReward))
                    continue;
                for (int next = k + 1; next < own.Count && events[own[next]].TimeMs <= e.TimeMs + TriggerDelay; ++next)
                    if (events[own[next]].Type == SniffEventType.Chat)
                    {
                        if (!beginnings.TryGetValue(guid, out var times))
                            times = beginnings[guid] = new List<long>();
                        times.Add(e.TimeMs);
                        break;
                    }
            }
    }

    private void FindUnisons()
    {
        var groups = new Dictionary<(uint entry, SniffEventType type, uint id), List<int>>();
        for (int i = 0; i < events.Count; ++i)
        {
            var e = events[i];
            if (e.Entry is not { } entry || e.Type is not (SniffEventType.Emote or SniffEventType.EmoteState or SniffEventType.StandState or SniffEventType.AnimKitOneshot or SniffEventType.Chat) || e.Guid == null || !CanAct(e.Guid))
                continue;
            var key = (entry, e.Type, IdOf(e));
            if (!groups.TryGetValue(key, out var group))
                group = groups[key] = new List<int>();
            if (group.Count > 0 && e.TimeMs - events[group[0]].TimeMs > UnisonMs)
                group.Clear();
            group.Add(i);
            if (group.Count == UnisonCount)
                unisons.UnionWith(group);
            else if (group.Count > UnisonCount)
                unisons.Add(i);
        }
    }

    private readonly record struct ActOfEntry(uint Entry, SniffEventType Type, uint Id)
    {
        public static ActOfEntry Of(SniffEvent e) => new(e.Entry ?? 0, e.Type, IdOf(e));
    }

    /// <summary>What a script does together with a summon or with an act of somebody else.</summary>
    private static bool IsOrder(SniffEventType type) => type is SniffEventType.Chat or SniffEventType.SpellCast or SniffEventType.SpellCastStart;

    private bool IsAnswer(SniffEvent e) => e.Type is SniffEventType.Spawn or SniffEventType.Despawn or SniffEventType.SpellCast && IsUnexplained(e.Guid!);

    private bool IsUnexplained(string guid) => objects.TryGetValue(guid, out var info) && info is { Spawned: true, SummonedBy: null, SummonedByPlayer: false };

    private void AddTime(ActOfEntry act, long time)
    {
        if (!timesOfAct.TryGetValue(act, out var times))
            times = timesOfAct[act] = new List<long>();
        // several at the same moment are one time
        if (times.Count == 0 || time - times[^1] > SameMomentMs)
            times.Add(time);
    }

    /// <summary>Most of the times when the one happens the other one does, too, and the other way round.</summary>
    private bool AreAlwaysTogether(ActOfEntry one, ActOfEntry other)
    {
        if (togetherWith.TryGetValue((one, other), out var known))
            return known;
        var together = false;
        if (timesOfAct.TryGetValue(one, out var ofOne) && timesOfAct.TryGetValue(other, out var ofOther))
        {
            int both = 0;
            for (int i = 0, k = 0; i < ofOne.Count && k < ofOther.Count;)
                if (Math.Abs(ofOne[i] - ofOther[k]) <= SameMomentMs)
                {
                    ++both;
                    ++i;
                    ++k;
                }
                else if (ofOne[i] < ofOther[k])
                    ++i;
                else
                    ++k;
            together = both >= TogetherCount && both * 2 > ofOne.Count && both * 2 > ofOther.Count;
        }
        return togetherWith[(one, other)] = together;
    }

    /// <summary>When an object came and when it went.</summary>
    private readonly record struct Life(string Guid, long From, long To)
    {
        public bool ComesOrGoesAt(long time) => Math.Abs(time - From) <= SameMomentMs || Math.Abs(time - To) <= SameMomentMs;
    }

    /// <summary>Creatures and objects which came and went again while the player watched, and the sniff doesn't tell who
    /// summoned them. What comes back to life stays, and what is killed disappears for another reason.</summary>
    private void FindHelpers()
    {
        foreach (var (guid, own) in eventsOf)
        {
            if (!CanAct(guid) || objects[guid] is not { Spawned: true, SummonedBy: null, SummonedByPlayer: false } info || events[own[0]].Type != SniffEventType.Spawn)
                continue;
            long from = events[own[0]].TimeMs;
            foreach (var index in own)
            {
                var e = events[index];
                if (e.TimeMs - from > MaxLife || e.Type is SniffEventType.Death or SniffEventType.CombatEnter)
                    break;
                if (e.Type != SniffEventType.Despawn)
                    continue;
                var life = new Life(guid, from, e.TimeMs);
                helpers[guid] = life;
                if (!helpersOfEntry.TryGetValue(info.Entry, out var all))
                    all = helpersOfEntry[info.Entry] = new List<Life>();
                all.Add(life);
                break;
            }
        }
    }

    /// <summary>The helper comes or goes just when the other one does something, and most of its kind do so.</summary>
    private bool IsHelperOf(Life helper, string other)
    {
        if (!objects.TryGetValue(other, out var info) || !objects.TryGetValue(helper.Guid, out var own) || !ActsWith(helper, other))
            return false;
        var key = (own.Entry, info.Entry);
        if (companions.TryGetValue(key, out var known))
            return known;
        int together = 0;
        var all = helpersOfEntry[own.Entry];
        foreach (var life in all)
            for (int i = events.FirstAt(life.From - SameMomentMs); i < events.Count && events[i].TimeMs <= life.To + SameMomentMs; ++i)
                if (events[i] is { Guid: { } guid } e && e.Entry == info.Entry && guid != life.Guid && life.ComesOrGoesAt(e.TimeMs) && IsActAt(guid, i))
                {
                    ++together;
                    break;
                }
        return companions[key] = together * 2 >= all.Count;
    }

    private bool ActsWith(Life helper, string other)
    {
        if (!eventsOf.TryGetValue(other, out var own))
            return false;
        for (int k = FirstOf(own, helper.From - SameMomentMs); k < own.Count && events[own[k]].TimeMs <= helper.To + SameMomentMs; ++k)
            if (helper.ComesOrGoesAt(events[own[k]].TimeMs) && IsAct(own, k) && !InFight(own, k))
                return true;
        return false;
    }

    private bool ActsAt(string guid, long time)
    {
        if (!eventsOf.TryGetValue(guid, out var own))
            return false;
        for (int k = FirstOf(own, time - SameMomentMs); k < own.Count && events[own[k]].TimeMs <= time + SameMomentMs; ++k)
            if (events[own[k]].Type != SniffEventType.Move && IsAct(own, k) && !InFight(own, k))
                return true;
        return false;
    }

    private bool IsActAt(string guid, int index) => eventsOf.TryGetValue(guid, out var own) && IndexIn(own, index) is >= 0 and var k && IsAct(own, k) && !InFight(own, k);

    /// <summary>Why there is no scene, for the user.</summary>
    public static string Describe(RelatedSceneFailure failure) => failure switch
    {
        RelatedSceneFailure.NothingToStartFrom => "This packet is not about a creature or a gameobject, and it is not something the player does which can start a scene (a quest, a gossip option, a spell, an item, an area trigger).\n\nSelect a packet of the scene itself, e.g. a text, a spell or a move of a creature.",
        RelatedSceneFailure.NothingFollows => $"Nothing follows this action of the player within {TriggerDelay / 1000} seconds: nothing is summoned and no creature near speaks, and who it was done with does nothing within {MaxPause / 1000} seconds.",
        _ => $"Nothing else happens around this packet: within {MaxPause / 1000} seconds before and after it no creature or gameobject of the packet does anything more, and nobody acts on them or speaks next to them."
    };

    /// <summary>The time of the packet as the events count it; packetActor = who the packet is about when no event tells.</summary>
    public RelatedScene? Find(int packet, long time, string? packetActor, out RelatedSceneFailure failure)
    {
        // a cancelled search can still run when the next one begins, and what is known of habits is kept
        lock (habits)
            return FindScene(packet, time, packetActor, out failure);
    }

    private RelatedScene? FindScene(int packet, long time, string? packetActor, out RelatedSceneFailure failure)
    {
        var search = new Search(this, time);
        bool any = false;
        for (int i = events.FirstOfPacket(packet); i < events.Count && events[i].Packet == packet; ++i)
        {
            var e = events[i];
            any = true;
            search.Start(e);
        }
        if (!any && packetActor != null)
            search.Start(packetActor);
        if (search.Actors.Count == 0 && !search.IsAction && !search.IsMoment)
        {
            failure = RelatedSceneFailure.NothingToStartFrom;
            return null;
        }
        int seeds = search.Actors.Count;
        search.Grow();
        if (search.Actors.Count == 0 || search.From == search.To && search.Actors.Count == seeds && search.Opponents.Count == 0 && search.Trigger == null)
        {
            failure = search.IsAction ? RelatedSceneFailure.NothingFollows : RelatedSceneFailure.NothingAround;
            return null;
        }

        int first = events.FirstAt(search.From), last = events.FirstAt(search.To + 1) - 1;
        failure = RelatedSceneFailure.None;
        return new RelatedScene
        {
            FromPacket = Math.Min(packet, first < events.Count ? events[first].Packet : packet),
            ToPacket = Math.Max(packet, last >= 0 ? events[last].Packet : packet),
            Actors = search.AllActors(),
            Packets = search.PacketsOfPlayer(first, last, packet),
            TriggerPacket = search.Trigger
        };
    }

    private sealed class Search
    {
        private readonly RelatedSceneFinder finder;
        private readonly IReadOnlyList<SniffEvent> events;
        private readonly long start;
        public readonly HashSet<string> Actors = new();
        /// <summary>Who the actors fight: they are shown, but who else they fight and what they do later is not the scene.</summary>
        public readonly HashSet<string> Opponents = new();
        /// <summary>The actors who were only near: who is near them is not near the scene.</summary>
        private readonly HashSet<string> neighbours = new();
        public long From, To;
        /// <summary>The packet is an action of the player: what begins right after it is its scene.</summary>
        public bool IsAction;
        /// <summary>The packet tells only a moment (a phase, an aura of the player): what goes on around it.</summary>
        public bool IsMoment;
        public int? Trigger;
        // of the lines of the actors
        private long firstLine = long.MaxValue / 2, lastLine = long.MinValue / 2;
        // it reaches no further
        private long earliest, latest;
        private uint? usedSpell;

        public Search(RelatedSceneFinder finder, long start)
        {
            this.finder = finder;
            events = finder.events;
            this.start = From = To = start;
            earliest = start - MaxLength;
            latest = start + MaxLength;
        }

        public void Start(string actor) => Add(actor);

        public void Start(SniffEvent e)
        {
            // (who it hits in a fight is found as for every other packet of the scene)
            if (e.Guid != null && finder.eventsOf.TryGetValue(e.Guid, out var own) && finder.InFight(own, finder.IndexIn(own, e)))
                Add(e.Guid);
            else
                AddParticipants(e);
            if (IsTrigger(e.Type) || e.Guid == finder.player && e.Type is SniffEventType.SpellCast or SniffEventType.SpellCastStart)
                IsAction = true;
            else if (e.Guid == null || e.Guid == finder.player)
                IsMoment = true;
            if (e.Guid == null || e.Guid == finder.player)
                usedSpell ??= e.Spell;
        }

        /// <summary>The scene lies between two of them.</summary>
        private void Limit()
        {
            foreach (var actor in Actors)
                if (finder.beginnings.TryGetValue(actor, out var times))
                    foreach (var time in times)
                        if (time <= start)
                            earliest = Math.Max(earliest, time);
                        else
                        {
                            latest = Math.Min(latest, time - 1);
                            break;
                        }
        }

        public void Grow()
        {
            // each round adds an actor or widens the range, both have a limit
            bool changed = true;
            while (changed)
            {
                changed = false;
                Limit();
                foreach (var actor in Actors)
                    changed |= Extend(actor);
                changed |= Link();
                changed |= FindHelpers();
                if (!changed)
                    changed = FindTrigger();
            }
            FindObedient();
            FindOpponents();
            FindUsedObjects();
            FindChangedObjects();
            FindDead();
            FindAnswering();
        }

        /// <summary>Who comes or goes at the very moment when an actor does something, and whose helper an actor is.</summary>
        private bool FindHelpers()
        {
            bool changed = false;
            for (int i = events.FirstAt(From - SameMomentMs); i < events.Count && events[i].TimeMs <= To + SameMomentMs; ++i)
            {
                var e = events[i];
                if (e.Guid == null || Actors.Contains(e.Guid) || !finder.CanAct(e.Guid))
                    continue;
                if (e.Type is SniffEventType.Spawn or SniffEventType.Despawn && finder.helpers.TryGetValue(e.Guid, out var life) && IsHelper(life, e.TimeMs) ||
                    e.Type != SniffEventType.Move && IsScripted(e.Type) && HasHelper(e, i))
                    changed |= Add(e.Guid);
            }
            return changed;
        }

        private bool IsHelper(Life life, long time)
        {
            foreach (var actor in Actors)
                if (IsClose(life.Guid, actor, time) && finder.IsHelperOf(life, actor))
                    return true;
            return false;
        }

        private bool HasHelper(SniffEvent e, int index)
        {
            foreach (var actor in Actors)
                if (finder.helpers.TryGetValue(actor, out var life) && life.ComesOrGoesAt(e.TimeMs) && finder.IsActAt(e.Guid!, index) && IsClose(actor, e.Guid!, e.TimeMs) &&
                    finder.IsHelperOf(life, e.Guid!))
                    return true;
            return false;
        }

        private bool IsClose(string one, string other, long time) =>
            finder.PlaceAt(one, time) is { } a && finder.PlaceAt(other, time) is { } b && Vector3.Distance(a, b) <= HelperDistance;

        /// <summary>After the actors and the range are known: they change neither, so what is found does not depend on
        /// the packet the search began with.</summary>
        private void FindOpponents()
        {
            for (int i = events.FirstAt(From); i < events.Count && events[i].TimeMs <= To && Actors.Count + Opponents.Count < MaxActors; ++i)
            {
                var e = events[i];
                if (e.Guid == null || e.Target == null && e.Targets == null || !IsScripted(e.Type) || !finder.eventsOf.TryGetValue(e.Guid, out var own))
                    continue;
                int k = IndexIn(own, i);
                if (Actors.Contains(e.Guid))
                {
                    if (finder.IsAct(own, k) && finder.InFight(own, k))
                        AddParticipants(e, true);
                }
                else if (finder.CanAct(e.Guid) && Involves(e) && finder.IsAct(own, k) && finder.InFight(own, k))
                    Add(e.Guid, true);
            }
        }

        /// <summary>Who does the same as others right after a line: shown, but what the crowd does later is not the scene.</summary>
        private void FindObedient()
        {
            long line = long.MinValue / 2;
            for (int i = events.FirstAt(From); i < events.Count && events[i].TimeMs <= Math.Max(To, line + OrderDelay); ++i)
            {
                var e = events[i];
                if (e.Guid == null)
                    continue;
                if (e.Type == SniffEventType.Chat && Actors.Contains(e.Guid))
                    line = e.TimeMs;
                else if (finder.unisons.Contains(i) && e.TimeMs - line <= OrderDelay && !Actors.Contains(e.Guid) && Near(finder.PlaceAt(e.Guid, e.TimeMs), e.TimeMs, TalkDistance) && Add(e.Guid, true))
                    To = Math.Max(To, e.TimeMs);
            }
        }

        /// <summary>Who always comes, goes or casts when an actor says or casts something, also in a fight.</summary>
        private void FindAnswering()
        {
            for (int i = events.FirstAt(From - SameMomentMs); i < events.Count && events[i].TimeMs <= To + SameMomentMs; ++i)
                if (events[i] is { Guid: { } guid, Entry: not null } e && !Actors.Contains(guid) && finder.CanAct(guid) && finder.IsAnswer(e) && IsWithAct(e))
                    Add(guid, true);
        }

        private bool IsWithAct(SniffEvent e)
        {
            for (int i = events.FirstAt(e.TimeMs - SameMomentMs); i < events.Count && events[i].TimeMs <= e.TimeMs + SameMomentMs; ++i)
                if (events[i] is { Guid: { } guid, Entry: not null } act && IsOrder(act.Type) && Actors.Contains(guid) && finder.AreAlwaysTogether(ActOfEntry.Of(e), ActOfEntry.Of(act)))
                    return true;
            return false;
        }

        /// <summary>Whose death an actor comments.</summary>
        private void FindDead()
        {
            for (int i = events.FirstAt(From - SameMomentMs); i < events.Count && events[i].TimeMs <= To; ++i)
                if (events[i] is { Type: SniffEventType.Death, Guid: { } guid } e && !Actors.Contains(guid) && Near(finder.PlaceAt(guid, e.TimeMs), e.TimeMs, TalkDistance) && IsCommented(i))
                    Add(guid, true);
        }

        private bool IsCommented(int death)
        {
            for (int i = death + 1; i < events.Count && events[i].TimeMs <= events[death].TimeMs + SameMomentMs; ++i)
                if (events[i] is { Type: SniffEventType.Chat, Guid: { } guid } line && Actors.Contains(guid) && !finder.IsHabit(line, true))
                    return true;
            return false;
        }

        /// <summary>The player can use them before and after it too, so they don't widen it either.</summary>
        private void FindUsedObjects()
        {
            for (int i = events.FirstAt(From); i < events.Count && events[i].TimeMs <= To; ++i)
                if (events[i] is { Type: SniffEventType.PlayerUseGameobject, Guid: { } guid } e && !Actors.Contains(guid) && Near(finder.PlaceAt(guid, e.TimeMs), e.TimeMs, UsedObjectDistance))
                    Add(guid, true);
        }

        /// <summary>What changes right next to an actor, e.g. the cage from which it is set free, by a spell or by another player: it speaks only when it is out.</summary>
        private void FindChangedObjects()
        {
            for (int i = events.FirstAt(From - TriggerDelay); i < events.Count && events[i].TimeMs <= To; ++i)
                if (events[i] is { Type: SniffEventType.GameobjectState, Guid: { } guid } e && !Actors.Contains(guid) && Near(finder.PlaceAt(guid, e.TimeMs), e.TimeMs, ChangedObjectDistance))
                    Add(guid, true);
        }

        private bool AddParticipants(SniffEvent e, bool fight = false)
        {
            bool added = Add(e.Guid) | Add(e.Target, fight);
            if (e.Targets is { Count: <= MaxHits } targets)
                foreach (var target in targets)
                    added |= Add(target, fight);
            return added;
        }

        private bool Add(string? guid, bool fight = false)
        {
            if (guid == null || !finder.CanAct(guid))
                return false;
            if (Actors.Contains(guid))
                return !fight && neighbours.Remove(guid);
            return Actors.Count + Opponents.Count < MaxActors && (fight ? Opponents : Actors).Add(guid);
        }

        /// <summary>It says what an actor of its entry said some time ago or will say, e.g. everybody whom the player sets free
        /// thanks for it: each of them has a scene of its own.</summary>
        private bool IsOfOtherPlay(SniffEvent e)
        {
            if (e is not { Type: SniffEventType.Chat, Entry: { } entry } || !finder.speakers.TryGetValue((entry, IdOf(e)), out var said))
                return false;
            foreach (var index in said)
                if (events[index] is var other && other.Guid != e.Guid && Math.Abs(other.TimeMs - e.TimeMs) > OrderDelay && Actors.Contains(other.Guid!))
                    return true;
            return false;
        }

        private bool AddNeighbour(string guid) => Add(guid) && neighbours.Add(guid);

        private bool AnyActsAt(long time)
        {
            foreach (var actor in Actors)
                if (finder.ActsAt(actor, time))
                    return true;
            return false;
        }

        private bool Involves(SniffEvent e)
        {
            if (e.Target != null && Actors.Contains(e.Target))
                return true;
            if (e.Targets is { Count: <= MaxHits } targets)
                foreach (var target in targets)
                    if (Actors.Contains(target))
                        return true;
            return false;
        }

        /// <summary>Widens the range over what the actor does with pauses shorter than <see cref="MaxPause"/>.</summary>
        private bool Extend(string actor)
        {
            if (!finder.eventsOf.TryGetValue(actor, out var own))
                return false;
            long from = From, to = To, first = firstLine, last = lastLine;
            // a walk, a fight or the life of a summon which began long before can still go on
            for (int k = finder.FirstOf(own, From - MaxPauseOfTalk - MaxLength); k < own.Count; ++k)
            {
                var e = events[own[k]];
                if (e.TimeMs > Math.Max(To + MaxPause, lastLine + MaxPauseOfTalk))
                    break;
                if (e.TimeMs > latest)
                    break;
                if (!finder.IsAct(own, k))
                    continue;
                long end = finder.EndOf(own, k);
                if (end < earliest)
                    continue;
                // (not what is said again and again: such lines would join an hour of a town)
                bool line = e.Type == SniffEventType.Chat && !finder.IsHabit(e, true);
                if (end < From - MaxPause && !(line && e.TimeMs >= firstLine - MaxPauseOfTalk) ||
                    e.TimeMs > To + MaxPause && !(line && e.TimeMs <= lastLine + MaxPauseOfTalk))
                    continue;
                // (only ever wider, or the search would not end)
                From = Math.Min(From, Math.Max(e.TimeMs, earliest));
                To = Math.Max(To, Math.Min(end, latest));
                if (line)
                {
                    firstLine = Math.Min(firstLine, e.TimeMs);
                    lastLine = Math.Max(lastLine, e.TimeMs);
                }
            }
            return From != from || To != to || firstLine != first || lastLine != last;
        }

        /// <summary>Who the actors act on, who acts on them, and who appears or speaks next to them.</summary>
        private bool Link()
        {
            bool changed = false;
            // who joins in after a pause is still of the scene, as what the actors do then is
            for (int i = events.FirstAt(Math.Max(earliest, From - MaxPause)); i < events.Count && events[i].TimeMs <= Math.Min(latest, To + MaxPause); ++i)
            {
                var e = events[i];
                if (e.Guid == null || !IsScripted(e.Type))
                    continue;
                if (e.Guid == finder.player)
                {
                    // the item or the spell which the player used, on whom
                    if (usedSpell != null && e.Spell == usedSpell && e.Type == SniffEventType.SpellCast && e.TimeMs >= start && e.TimeMs <= start + TriggerDelay)
                        changed |= AddParticipants(e);
                    continue;
                }
                if (!finder.eventsOf.TryGetValue(e.Guid, out var own))
                    continue;
                int k = IndexIn(own, i);
                if (Actors.Contains(e.Guid))
                {
                    if (finder.IsAct(own, k) && !finder.InFight(own, k))
                        changed |= AddParticipants(e);
                }
                else if (!finder.CanAct(e.Guid))
                    continue;
                else if (Involves(e))
                    changed |= finder.IsAct(own, k) && !finder.InFight(own, k) && Add(e.Guid);
                else if (e.Type == SniffEventType.Spawn)
                    changed |= Summoned(e, own, k) && Add(e.Guid);
                // (what the player summoned follows it and speaks next to any scene)
                else if (IsHeardOrSeen(e.Type))
                    changed |= finder.objects[e.Guid] is not { SummonedByPlayer: true } && !finder.InFight(own, k) && !finder.IsHabit(e, true) &&
                               !IsOfOtherPlay(e) && (!finder.IsOfCrowd(e) || e.Type != SniffEventType.Chat && AnyActsAt(e.TimeMs)) &&
                               Near(finder.PlaceAt(e.Guid, e.TimeMs), e.TimeMs, TalkDistance) && AddNeighbour(e.Guid);
            }
            // who summoned an actor
            foreach (var actor in Actors)
                if (finder.objects.TryGetValue(actor, out var info) && info.SummonedBy is { } summoner && Add(summoner))
                    return true;
            return changed;
        }

        private bool Summoned(SniffEvent spawn, List<int> own, int k)
        {
            var info = finder.objects.GetValueOrDefault(spawn.Guid!);
            if (info?.SummonedBy is { } summoner && Actors.Contains(summoner))
                return true;
            // the rest belongs to what the player did right before: its guardians and what comes back to life appear anywhere
            if (!(IsAction && spawn.TimeMs >= start && spawn.TimeMs <= start + TriggerDelay || Triggered(own[k])))
                return false;
            if (info != null && IsSummon(info))
                return info.SummonedByPlayer || info is { SummonedBy: null, CreatedBySpell: { } spell } && CastBefore(spell, own[k]);
            // and it does something then
            if (spawn.Position is not { } p || !Near(new Vector3(p[0], p[1], p[2]), spawn.TimeMs, SpawnDistance))
                return false;
            for (int next = k + 1; next < own.Count && events[own[next]].TimeMs <= spawn.TimeMs + MaxPause; ++next)
                if (finder.IsAct(own, next))
                    return true;
            return false;
        }

        /// <summary>The player or an actor cast it right before the event.</summary>
        private bool CastBefore(uint spell, int index)
        {
            for (int i = index - 1; i >= 0 && events[i].TimeMs >= events[index].TimeMs - TriggerDelay; --i)
                if (events[i] is { Type: SniffEventType.SpellCast or SniffEventType.SpellCastStart, Guid: { } caster } && events[i].Spell == spell && (caster == finder.player || Actors.Contains(caster)))
                    return true;
            return false;
        }

        /// <summary>The player did something with an actor right before the event.</summary>
        private bool Triggered(int index)
        {
            for (int i = index - 1; i >= 0 && events[i].TimeMs >= events[index].TimeMs - TriggerDelay; --i)
                if (IsTrigger(events[i].Type) && (events[i].Packet == Trigger || events[i].Guid is { } guid && Actors.Contains(guid)))
                    return true;
            return false;
        }

        private bool Near(Vector3? place, long time, float distance)
        {
            if (place is not { } at)
                return false;
            foreach (var actor in Actors)
                if (!neighbours.Contains(actor) && finder.PlaceAt(actor, time) is { } other && Vector3.Distance(at, other) <= distance)
                    return true;
            return (IsAction || IsMoment) && finder.PlayerAt(start) is { } playerAt && Vector3.Distance(at, playerAt) <= distance;
        }

        /// <summary>The last thing the player did right before the scene, with whom.</summary>
        private bool FindTrigger()
        {
            int first = events.FirstAt(From);
            for (int i = first - 1; i >= 0 && events[i].TimeMs >= From - TriggerDelay; --i)
            {
                var e = events[i];
                if (!IsTrigger(e.Type) || e.TimeMs < earliest)
                    continue;
                // (one with an actor is a part of the scene already) somebody else far away, e.g. a vendor: only when it
                // made the player summon an actor
                if (e.Guid != null && finder.PlaceAt(e.Guid, e.TimeMs) is { } place && !Near(place, e.TimeMs, TalkDistance) && AnyPlace(e.TimeMs) &&
                    !SummonedAfter(e.TimeMs))
                    return false;
                Trigger = e.Packet;
                From = e.TimeMs;
                Add(e.Guid);
                return true;
            }
            return false;
        }

        private bool SummonedAfter(long time)
        {
            foreach (var actor in Actors)
                if (finder.objects.TryGetValue(actor, out var info) && info.SummonedByPlayer && IsSummon(info) &&
                    finder.eventsOf.TryGetValue(actor, out var own) && events[own[0]] is { Type: SniffEventType.Spawn } spawn &&
                    spawn.TimeMs >= time && spawn.TimeMs <= time + TriggerDelay)
                    return true;
            return false;
        }

        private bool AnyPlace(long time)
        {
            foreach (var actor in Actors)
                if (finder.PlaceAt(actor, time) != null)
                    return true;
            return false;
        }

        public HashSet<string> AllActors()
        {
            Actors.UnionWith(Opponents);
            return Actors;
        }

        public List<int> PacketsOfPlayer(int first, int last, int packet)
        {
            var packets = new List<int> { packet };
            // the spells of the scene, their auras on the player belong to it too; and those of the items the player used
            HashSet<uint> spells = new(), used = new();
            long lastUse = long.MinValue / 2;
            for (int i = first; i <= last; ++i)
            {
                var e = events[i];
                if (e.Type == SniffEventType.PlayerUseGameobject && e.Guid != null && Actors.Contains(e.Guid))
                    lastUse = e.TimeMs;
                if (e.Spell is not { } spell)
                    continue;
                if (e.Type == SniffEventType.PlayerUseItem || e.Type == SniffEventType.SpellCast && e.Guid == finder.player && e.TimeMs - lastUse <= UseDelay)
                    used.Add(spell);
                else if (e.Guid != null && e.Type == SniffEventType.SpellCast && (Actors.Contains(e.Guid) || e.Guid == finder.player && Involves(e)))
                    spells.Add(spell);
            }
            for (int i = first; i <= last; ++i)
            {
                var e = events[i];
                if (e.Packet == packet || e.Guid != null && e.Guid != finder.player)
                    continue;
                bool belongs = e.Type switch
                {
                    SniffEventType.AuraApplied or SniffEventType.AuraRemoved => e.Spell is { } spell && (spells.Contains(spell) || used.Contains(spell)) || e.Target != null && Actors.Contains(e.Target),
                    SniffEventType.SpellCast or SniffEventType.SpellCastStart or SniffEventType.SpellCastFailed => e.Spell is { } spell && used.Contains(spell) || Involves(e),
                    SniffEventType.PlayerLeaveAreatrigger => false,
                    SniffEventType.PlayerEnterAreatrigger => e.Packet == Trigger,
                    // the rest of what the player does is its own fight
                    _ => e.Guid == null || e.Type is SniffEventType.VehicleEnter or SniffEventType.VehicleExit or SniffEventType.Move or SniffEventType.Jump or SniffEventType.Death or SniffEventType.DisplayChanged or SniffEventType.FactionChanged ||
                         e.Type.IsQuest()
                };
                if (belongs && packets[^1] != e.Packet)
                    packets.Add(e.Packet);
            }
            return packets;
        }
    }

    private static bool IsTrigger(SniffEventType type) => type is SniffEventType.QuestAccept or SniffEventType.QuestReward or SniffEventType.GossipSelect or SniffEventType.PlayerUseItem or
        SniffEventType.PlayerUseGameobject or SniffEventType.PlayerSpellClick or SniffEventType.PlayerEnterAreatrigger;

    /// <summary>Not what every creature is sent with when it comes in sight, and not the windows which the player opens.</summary>
    private static bool IsScripted(SniffEventType type) => type is not (SniffEventType.InRange or SniffEventType.OutOfRange or SniffEventType.MoveRandom or SniffEventType.Turn or SniffEventType.QuestMark or SniffEventType.GossipHello or
        SniffEventType.GossipMenu or SniffEventType.QuestDetails or SniffEventType.QuestOfferReward or SniffEventType.VendorList or SniffEventType.Loot);

    /// <summary>What ambient creatures do again and again.</summary>
    private static bool CanBeHabit(SniffEventType type) => type is SniffEventType.Emote or SniffEventType.Sound or SniffEventType.ObjectSound or SniffEventType.AnimKitOneshot or SniffEventType.AnimKitSet or
        SniffEventType.SpellVisualKit or SniffEventType.SpellVisual or SniffEventType.AuraApplied or SniffEventType.AuraRemoved or SniffEventType.SpellCastStart or SniffEventType.SpellCast or SniffEventType.SpellCastFailed or
        SniffEventType.Move or SniffEventType.Jump or SniffEventType.StandState or SniffEventType.EmoteState or SniffEventType.GameobjectCustomAnim or SniffEventType.GameobjectAnimKit or SniffEventType.GameobjectState or SniffEventType.Music;

    private bool CanAct(string guid) => guid != player && objects.TryGetValue(guid, out var info) &&
                                        info.ObjectType is not (UniversalHighGuid.Player or UniversalHighGuid.Pet or UniversalHighGuid.Item or UniversalHighGuid.Corpse or UniversalHighGuid.DynamicObject or UniversalHighGuid.Transport);

    private static bool IsSummon(SniffObjectInfo info) => info.Spawned && (info.SummonedBy != null || info.CreatedBySpell != null);

    /// <summary>The event (the k-th of its object) is something a scene is made of.</summary>
    private bool IsAct(List<int> own, int k)
    {
        var e = events[own[k]];
        if (!IsScripted(e.Type))
            return false;
        if (e.Type == SniffEventType.AuraApplied)
        {
            // the auras it had already, sent when it came in sight
            for (int before = k - 1; before >= 0 && e.TimeMs - events[own[before]].TimeMs <= InitialAurasMs; --before)
                if (events[own[before]].Type is SniffEventType.InRange or SniffEventType.Spawn)
                    return false;
        }
        return !IsHabit(e) || InFight(own, k);
    }

    /// <summary>With lines a line said again and again is one too: it makes nobody an actor, but the lines of a scene
    /// which is played several times stay a scene.</summary>
    private bool IsHabit(SniffEvent e, bool lines = false)
    {
        if (!(CanBeHabit(e.Type) || lines && e.Type == SniffEventType.Chat) || e.Guid == null || !eventsOf.TryGetValue(e.Guid, out var own))
            return false;
        var key = (e.Guid, e.Type, IdOf(e));
        if (habits.TryGetValue(key, out var habit))
            return habit;
        if (e.Entry is { } entry && timesOfEntry.GetValueOrDefault((entry, e.Type, key.Item3)) >= EntryHabitCount)
            return habits[key] = true;
        int count = 0;
        bool fight = false, moves = e.Type == SniffEventType.Move;
        for (int k = 0; k < own.Count && !habit; ++k)
        {
            var other = events[own[k]];
            if (other.Type is SniffEventType.CombatEnter or SniffEventType.CombatExit or SniffEventType.Death)
                fight = other.Type == SniffEventType.CombatEnter;
            else if (fight || other.Type != e.Type || IdOf(other) != key.Item3)
                continue;
            else if (!moves)
                habit = ++count >= HabitCount;
            else if (other.Position is { } end)
            {
                // a patrol comes back to where it was
                for (int earlier = 0; earlier < k && !habit; ++earlier)
                    habit = events[own[earlier]] is { Type: SniffEventType.Move, Position: { } before } && other.TimeMs - events[own[earlier]].TimeMs > MaxPause &&
                            Vector3.Distance(new Vector3(end[0], end[1], end[2]), new Vector3(before[0], before[1], before[2])) <= SamePlace;
            }
        }
        return habits[key] = habit;
    }

    private static uint IdOf(SniffEvent e) => e.Type == SniffEventType.Chat ? StableHash(e.Text) : e.Spell ?? (uint?)e.Emote ?? e.Sound ?? e.Id ?? 0;

    private static uint StableHash(string? text)
    {
        uint hash = 2166136261;
        if (text != null)
            foreach (var c in text)
                hash = (hash ^ c) * 16777619;
        return hash;
    }

    private bool InFight(List<int> own, int k) => states[own[k]].InFight;

    /// <summary>In one pass over its events: a boss has thousands of them.</summary>
    private void FindStates(List<int> own)
    {
        bool fight = false;
        int place = -1, last = -1, next = 0;
        for (int k = 0; k < own.Count; ++k)
        {
            var e = events[own[k]];
            // the last start or end of a fight before it, and the first one after it
            for (next = Math.Max(next, k); next < own.Count && !IsFightState(events[own[next]].Type); ++next) { }
            if (IsFightState(e.Type))
            {
                last = k;
                fight = e.Type == SniffEventType.CombatEnter;
            }
            if (IsPlace(e))
                place = k;
            var near = last >= 0 && e.TimeMs - events[own[last]].TimeMs <= CombatLineTime || next < own.Count && events[own[next]].TimeMs - e.TimeMs <= CombatLineTime;
            states[own[k]] = new State(fight || near, place);
        }
    }

    private static bool IsFightState(SniffEventType type) => type is SniffEventType.CombatEnter or SniffEventType.CombatExit or SniffEventType.Death;

    private static bool IsPlace(SniffEvent e) => e.Type is SniffEventType.Spawn or SniffEventType.InRange or SniffEventType.Move or SniffEventType.Jump && e.Position != null;

    /// <summary>When what the event starts is over: a walk, a cast, a fight, the life of a summon.</summary>
    private long EndOf(List<int> own, int k)
    {
        var e = events[own[k]];
        switch (e.Type)
        {
            case SniffEventType.Move or SniffEventType.Jump:
                return e.TimeMs + Math.Min(e.DurationMs ?? 0, MaxLife);
            case SniffEventType.SpellCastStart:
                return e.TimeMs + Math.Min(e.CastTimeMs ?? 0, MaxLife);
            case SniffEventType.CombatEnter:
                for (int next = k + 1; next < own.Count; ++next)
                    if (events[own[next]].Type is SniffEventType.CombatExit or SniffEventType.Death or SniffEventType.Despawn or SniffEventType.OutOfRange or SniffEventType.CombatEnter)
                        return events[own[next]].TimeMs;
                return e.TimeMs;
            case SniffEventType.Spawn when objects.TryGetValue(e.Guid!, out var info) && IsSummon(info):
                for (int next = k + 1; next < own.Count && events[own[next]].TimeMs - e.TimeMs <= MaxLife; ++next)
                    if (events[own[next]].Type == SniffEventType.Despawn)
                        return events[own[next]].TimeMs;
                return e.TimeMs;
            default:
                return e.TimeMs;
        }
    }

    /// <summary>Where the object is then, as far as its events tell; who sits on a vehicle is where the vehicle is.</summary>
    private Vector3? PlaceAt(string guid, long time, int depth = 0)
    {
        if (!objects.TryGetValue(guid, out var info))
            return null;
        if (info.IsPassenger)
        {
            if (info.RidesOn is not { } vehicle || depth > 2)
                return null;
            return PlaceAt(vehicle.ToHexString(), time, depth + 1);
        }
        if (eventsOf.TryGetValue(guid, out var own))
        {
            int until = FirstOf(own, time + 1) - 1;
            if (until >= 0 && states[own[until]].LastPlace is >= 0 and var known)
            {
                var e = events[own[known]];
                var p = e.Position!;
                // on its way: about that far along the path
                if (e is { Points: { Count: > 1 } points, DurationMs: > 0 } && time < e.TimeMs + e.DurationMs)
                    p = points[(int)((time - e.TimeMs) * (points.Count - 1) / e.DurationMs.Value)];
                return new Vector3(p[0], p[1], p[2]);
            }
        }
        return info.FirstPosition is { } first ? new Vector3(first[0], first[1], first[2]) : null;
    }

    private Vector3? PlayerAt(long time) => playerPath.Count == 0 ? null : playerPath[Math.Max(0, playerPath.LastUntil(time, static p => p.time))].at;

    /// <summary>The first one of the events of one object at that time or later.</summary>
    private int FirstOf(List<int> own, long time) => own.FirstFrom(time, timeOfEvent);

    private static int IndexIn(List<int> own, int index) => own.BinarySearch(index);

    private int IndexIn(List<int> own, SniffEvent e)
    {
        for (int k = FirstOf(own, e.TimeMs); k < own.Count; ++k)
            if (events[own[k]] == e)
                return k;
        return 0;
    }
}
