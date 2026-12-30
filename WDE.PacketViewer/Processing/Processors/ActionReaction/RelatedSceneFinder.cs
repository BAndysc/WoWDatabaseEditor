using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;
using WDE.Common.Utils;

namespace WDE.PacketViewer.Processing.Processors.ActionReaction;

/// <summary>
/// Finds the scene of a packet in the indexed events of a sniff: who acts together (who talks to, casts at, summons
/// or rides whom, who appears or speaks next to them) and from when to when, growing both until nothing changes, so
/// every packet of a scene leads to the same scene. Creatures which only stand, walk around or repeat what they do
/// all the time are left out.
/// </summary>
public sealed partial class RelatedSceneFinder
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
    private const float HelperDistance = 40;
    private const float UsedObjectDistance = 30;
    /// <summary>A cage is around the prisoner, a door is right before who leaves.</summary>
    private const float ChangedObjectDistance = 6;
    /// <summary>What an object which the player uses makes the player cast.</summary>
    private const int UseDelay = 1000;
    /// <summary>So many creatures of one entry which stand there say the same: a crowd, whoever is near.</summary>
    private const int CrowdCount = 3;
    /// <summary>So many of one entry do the same at once: they got an order.</summary>
    private const int UnisonCount = 3;
    private const int UnisonMs = 300;
    /// <summary>A script does it in one go, the server tells it in packets right after each other.</summary>
    private const int ChangeMs = 100;
    /// <summary>An order is obeyed that soon.</summary>
    private const int OrderDelay = 3000;
    /// <summary>A line this close to a fight or a death is the one of the fight.</summary>
    private const int CombatLineTime = 3000;

    private readonly IReadOnlyList<SniffEvent> events;
    private readonly Func<int, long> timeOfEvent;
    private readonly Dictionary<string, SniffObjectInfo> objects = new();
    private readonly Dictionary<string, List<int>> eventsOf = new();
    private readonly Dictionary<(string guid, SniffEventType type, uint id), bool> habits = new();
    private readonly Dictionary<ActOfEntry, int> timesOfEntry = new();
    private readonly Dictionary<(uint entry, bool speaks, uint line), HashSet<string>> crowds = new();
    /// <summary>Who says a line, and when.</summary>
    private readonly Dictionary<(uint entry, uint line), List<int>> speakers = new();
    private readonly ActTimes timesOfAct = new();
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
    private readonly PlayerTrack? playerTrack;

    private static readonly ConditionalWeakTable<SniffEventCollector, RelatedSceneFinder> OfSniffs = new();

    /// <summary>The one of a sniff which is collected completely, made once.</summary>
    public static RelatedSceneFinder Of(SniffEventCollector sniff) => OfSniffs.GetValue(sniff, static s =>
    {
        string? player = null;
        if (s.PlayerGuid is { } guid)
            player = guid.ToHexString();
        return new RelatedSceneFinder(s.Events, s.Objects.Values, player, s.PlayerTrack);
    });

    /// <summary>The events in the order of the packets and of time; where the player was, null = unknown.</summary>
    public RelatedSceneFinder(IReadOnlyList<SniffEvent> events, IEnumerable<SniffObjectInfo> objects, string? player,
        PlayerTrack? playerTrack = null)
    {
        this.events = events;
        timeOfEvent = index => events[index].TimeMs;
        this.player = player;
        this.playerTrack = playerTrack;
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
                if (!speakers.TryGetValue((speaker, ActOfEntry.IdOf(e)), out var said))
                    speakers[(speaker, ActOfEntry.IdOf(e))] = said = new List<int>();
                said.Add(i);
            }
            if (e.Entry != null && (IsOrder(e.Type) || IsAnswer(e)))
                timesOfAct.Add(ActOfEntry.Of(e), e.TimeMs);
            // (each play of a scene can summon its own actors)
            if (IsHeardOrSeen(e.Type) && e.Entry is { } kind && this.objects.TryGetValue(guid, out var stands) && !stands.Spawned)
            {
                if (!crowds.TryGetValue(CrowdOf(kind, e), out var who))
                    crowds[CrowdOf(kind, e)] = who = new HashSet<string>();
                who.Add(guid);
            }
            if (e.Entry != null && CanBeHabit(e.Type) && e.Type != SniffEventType.Move)
            {
                var key = ActOfEntry.Of(e);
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

    private static (uint entry, bool speaks, uint line) CrowdOf(uint entry, SniffEvent e) => e.Type == SniffEventType.Chat ? (entry, true, ActOfEntry.IdOf(e)) : (entry, false, 0);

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
        var groups = new Dictionary<ActOfEntry, List<int>>();
        for (int i = 0; i < events.Count; ++i)
        {
            var e = events[i];
            if (e.Entry == null || e.Type is not (SniffEventType.Emote or SniffEventType.EmoteState or SniffEventType.StandState or SniffEventType.AnimKitOneshot or SniffEventType.Chat) || e.Guid == null || !CanAct(e.Guid))
                continue;
            var key = ActOfEntry.Of(e);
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

    /// <summary>What a script does together with a summon or with an act of somebody else.</summary>
    private static bool IsOrder(SniffEventType type) => type is SniffEventType.Chat or SniffEventType.SpellCast or SniffEventType.SpellCastStart;

    private bool IsAnswer(SniffEvent e) => e.Type is SniffEventType.Spawn or SniffEventType.Despawn or SniffEventType.SpellCast && IsUnexplained(e.Guid!);

    private bool IsUnexplained(string guid) => objects.TryGetValue(guid, out var info) && info is { Spawned: true, SummonedBy: null, SummonedByPlayer: false };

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

    private static bool IsTrigger(SniffEvent e) => e.Type is SniffEventType.QuestAccept or SniffEventType.QuestReward or SniffEventType.GossipSelect or SniffEventType.PlayerUseItem or
        SniffEventType.PlayerUseGameobject or SniffEventType.PlayerSpellClick or SniffEventType.PlayerEnterAreatrigger ||
        e is { Type: SniffEventType.PlayerTextEmote, Guid: not null, Id: { } emote } && !TextEmotes.IsByClient(emote);

    /// <summary>Not what every creature is sent with when it comes in sight, and not the windows which the player opens.</summary>
    private static bool IsScripted(SniffEventType type) => type is not (SniffEventType.InRange or SniffEventType.OutOfRange or SniffEventType.MoveRandom or SniffEventType.Turn or SniffEventType.QuestMark or SniffEventType.GossipHello or
        SniffEventType.GossipMenu or SniffEventType.QuestDetails or SniffEventType.QuestOfferReward or SniffEventType.VendorList or SniffEventType.Loot);

    /// <summary>What ambient creatures do again and again.</summary>
    private static bool CanBeHabit(SniffEventType type) => type is SniffEventType.Emote or SniffEventType.Sound or SniffEventType.ObjectSound or SniffEventType.AnimKitOneshot or SniffEventType.AnimKitSet or
        SniffEventType.SpellVisualKit or SniffEventType.SpellVisual or SniffEventType.AuraApplied or SniffEventType.AuraRemoved or SniffEventType.SpellCastStart or SniffEventType.SpellCast or SniffEventType.SpellCastFailed or
        SniffEventType.Move or SniffEventType.Jump or SniffEventType.Teleported or SniffEventType.StandState or SniffEventType.EmoteState or SniffEventType.GameobjectCustomAnim or SniffEventType.GameobjectAnimKit or SniffEventType.GameobjectState or SniffEventType.Music;

    private bool CanAct(string guid) => guid != player && objects.TryGetValue(guid, out var info) &&
                                        info.ObjectType is not (UniversalHighGuid.Player or UniversalHighGuid.Pet or UniversalHighGuid.Item or UniversalHighGuid.Corpse or UniversalHighGuid.DynamicObject or UniversalHighGuid.Transport);

    private static bool IsSummon(SniffObjectInfo info) => info.Spawned && (info.SummonedBy != null || info.CreatedBySpell != null);

    /// <summary>The player of the sniff summoned it, and not somebody else around.</summary>
    private bool IsOfOwnPlayer(SniffObjectInfo info) => info.SummonedByPlayer && (player == null || info.SummonedBy == null || info.SummonedBy == player);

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
        var key = (e.Guid, e.Type, ActOfEntry.IdOf(e));
        if (habits.TryGetValue(key, out var habit))
            return habit;
        if (e.Entry != null && timesOfEntry.GetValueOrDefault(ActOfEntry.Of(e)) >= EntryHabitCount)
            return habits[key] = true;
        int count = 0;
        bool fight = false, moves = e.Type == SniffEventType.Move;
        for (int k = 0; k < own.Count && !habit; ++k)
        {
            var other = events[own[k]];
            if (other.Type is SniffEventType.CombatEnter or SniffEventType.CombatExit or SniffEventType.Death)
                fight = other.Type == SniffEventType.CombatEnter;
            else if (fight || other.Type != e.Type || ActOfEntry.IdOf(other) != key.Item3)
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

    private static bool IsPlace(SniffEvent e) => e.Type is SniffEventType.Spawn or SniffEventType.InRange or SniffEventType.Move or SniffEventType.Jump or SniffEventType.Teleported && e.Position != null;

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

    private Vector3? PlayerAt(long time) => (playerTrack?.PlaceAt(time) ?? playerTrack?.FirstPlace) is { } at ? new Vector3(at.X, at.Y, at.Z) : null;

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
