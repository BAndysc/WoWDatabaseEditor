using System;
using System.Collections.Generic;
using System.Numerics;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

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
    private const int MaxActors = 40;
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
    /// <summary>A line this close to a fight or a death is the one of the fight.</summary>
    private const int CombatLineTime = 3000;

    private readonly IReadOnlyList<SniffEvent> events;
    private readonly Dictionary<string, SniffObjectInfo> objects = new();
    private readonly Dictionary<string, List<int>> eventsOf = new();
    private readonly Dictionary<(string guid, SniffEventType type, uint id), bool> habits = new();
    private readonly Dictionary<(uint entry, SniffEventType type, uint id), int> timesOfEntry = new();
    private readonly string? player;
    private readonly IReadOnlyList<(long time, Vector3 at)> playerPath;

    /// <summary>The events in the order of the packets and of time; where the player was in the order of time, null = unknown.</summary>
    public RelatedSceneFinder(IReadOnlyList<SniffEvent> events, IEnumerable<SniffObjectInfo> objects, string? player,
        IReadOnlyList<(long time, Vector3 at)>? playerPath = null)
    {
        this.events = events;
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
            if (e.Entry is { } entry && CanBeHabit(e.Type) && e.Type != SniffEventType.Move)
            {
                var key = (entry, e.Type, IdOf(e));
                timesOfEntry[key] = timesOfEntry.GetValueOrDefault(key) + 1;
            }
        }
    }

    /// <summary>The time of the packet as the events count it; packetActor = who the packet is about when no event tells.</summary>
    public RelatedScene? Find(int packet, long time, string? packetActor, out RelatedSceneFailure failure)
    {
        var search = new Search(this, time);
        bool any = false;
        for (int i = FirstOfPacket(packet); i < events.Count && events[i].Packet == packet; ++i)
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

        int first = FirstAt(search.From), last = FirstAt(search.To + 1) - 1;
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
        public long From, To;
        /// <summary>The packet is an action of the player: what begins right after it is its scene.</summary>
        public bool IsAction;
        /// <summary>The packet tells only a moment (a phase, an aura of the player): what goes on around it.</summary>
        public bool IsMoment;
        public int? Trigger;
        // of the lines of the actors
        private long firstLine = long.MaxValue / 2, lastLine = long.MinValue / 2;
        private uint? usedSpell;

        public Search(RelatedSceneFinder finder, long start)
        {
            this.finder = finder;
            events = finder.events;
            this.start = From = To = start;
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

        public void Grow()
        {
            // each round adds an actor or widens the range, both have a limit
            bool changed = true;
            while (changed)
            {
                changed = false;
                foreach (var actor in Actors)
                    changed |= Extend(actor);
                changed |= Link();
                if (!changed)
                    changed = FindTrigger();
            }
            FindOpponents();
        }

        /// <summary>After the actors and the range are known: they change neither, so what is found does not depend on
        /// the packet the search began with.</summary>
        private void FindOpponents()
        {
            for (int i = finder.FirstAt(From); i < events.Count && events[i].TimeMs <= To && Actors.Count + Opponents.Count < MaxActors; ++i)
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
            if (guid == null || Actors.Contains(guid) || !finder.CanAct(guid))
                return false;
            return Actors.Count + Opponents.Count < MaxActors && (fight ? Opponents : Actors).Add(guid);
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
                if (!finder.IsAct(own, k))
                    continue;
                long end = finder.EndOf(own, k);
                // (not what is said again and again: such lines would join an hour of a town)
                bool line = e.Type == SniffEventType.Chat && !finder.IsHabit(e, true);
                if (end < From - MaxPause && !(line && e.TimeMs >= firstLine - MaxPauseOfTalk) ||
                    e.TimeMs > To + MaxPause && !(line && e.TimeMs <= lastLine + MaxPauseOfTalk))
                    continue;
                // (only ever wider, or the search would not end)
                From = Math.Min(From, Math.Max(e.TimeMs, start - MaxLength));
                To = Math.Max(To, Math.Min(end, start + MaxLength));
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
            for (int i = finder.FirstAt(From - MaxPause); i < events.Count && events[i].TimeMs <= To + MaxPause; ++i)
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
                else if (e.Type is SniffEventType.Chat or SniffEventType.GameobjectState or SniffEventType.GameobjectCustomAnim or SniffEventType.GameobjectAnimKit)
                    changed |= finder.objects[e.Guid] is not { SummonedByPlayer: true } && !finder.InFight(own, k) && !finder.IsHabit(e, true) &&
                               Near(finder.PlaceAt(e.Guid, e.TimeMs), e.TimeMs, TalkDistance) && Add(e.Guid);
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
                return info.SummonedByPlayer;
            // and it does something then
            if (spawn.Position is not { } p || !Near(new Vector3(p[0], p[1], p[2]), spawn.TimeMs, SpawnDistance))
                return false;
            for (int next = k + 1; next < own.Count && events[own[next]].TimeMs <= spawn.TimeMs + MaxPause; ++next)
                if (finder.IsAct(own, next))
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
                if (finder.PlaceAt(actor, time) is { } other && Vector3.Distance(at, other) <= distance)
                    return true;
            return (IsAction || IsMoment) && finder.PlayerAt(start) is { } playerAt && Vector3.Distance(at, playerAt) <= distance;
        }

        /// <summary>The last thing the player did right before the scene, with whom.</summary>
        private bool FindTrigger()
        {
            int first = finder.FirstAt(From);
            for (int i = first - 1; i >= 0 && events[i].TimeMs >= From - TriggerDelay; --i)
            {
                var e = events[i];
                if (!IsTrigger(e.Type) || e.TimeMs < start - MaxLength)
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
            for (int i = first; i <= last; ++i)
            {
                var e = events[i];
                if (e.Spell is not { } spell)
                    continue;
                if (e.Type == SniffEventType.PlayerUseItem)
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

    private bool InFight(List<int> own, int k)
    {
        long time = events[own[k]].TimeMs;
        bool fight = false;
        for (int i = 0; i < own.Count; ++i)
        {
            var e = events[own[i]];
            if (e.TimeMs > time + CombatLineTime)
                break;
            if (e.Type is not (SniffEventType.CombatEnter or SniffEventType.CombatExit or SniffEventType.Death))
                continue;
            if (Math.Abs(e.TimeMs - time) <= CombatLineTime)
                return true;
            fight = e.Type == SniffEventType.CombatEnter;
        }
        return fight;
    }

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
            for (int i = FirstOf(own, time + 1) - 1; i >= 0; --i)
            {
                var e = events[own[i]];
                if (e.Type is not (SniffEventType.Spawn or SniffEventType.InRange or SniffEventType.Move or SniffEventType.Jump) || e.Position is not { } p)
                    continue;
                // on its way: about that far along the path
                if (e is { Points: { Count: > 1 } points, DurationMs: > 0 } && time < e.TimeMs + e.DurationMs)
                    p = points[(int)((time - e.TimeMs) * (points.Count - 1) / e.DurationMs.Value)];
                return new Vector3(p[0], p[1], p[2]);
            }
        return info.FirstPosition is { } first ? new Vector3(first[0], first[1], first[2]) : null;
    }

    private Vector3? PlayerAt(long time)
    {
        int low = 0, high = playerPath.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (playerPath[middle].time <= time)
                low = middle + 1;
            else
                high = middle;
        }
        return low > 0 ? playerPath[low - 1].at : playerPath.Count > 0 ? playerPath[0].at : null;
    }

    private int FirstOfPacket(int packet)
    {
        int low = 0, high = events.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (events[middle].Packet < packet)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    /// <summary>The first event at that time or later.</summary>
    private int FirstAt(long time)
    {
        int low = 0, high = events.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (events[middle].TimeMs < time)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    /// <summary>The same in the events of one object.</summary>
    private int FirstOf(List<int> own, long time)
    {
        int low = 0, high = own.Count;
        while (low < high)
        {
            int middle = (low + high) / 2;
            if (events[own[middle]].TimeMs < time)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }

    private static int IndexIn(List<int> own, int index) => own.BinarySearch(index);

    private int IndexIn(List<int> own, SniffEvent e)
    {
        for (int k = FirstOf(own, e.TimeMs); k < own.Count; ++k)
            if (events[own[k]] == e)
                return k;
        return 0;
    }
}
