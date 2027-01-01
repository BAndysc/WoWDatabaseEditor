using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors.ActionReaction;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Stories;

public enum QuestStep
{
    Accept,
    /// <summary>The player does something while it has the quest</summary>
    Action,
    TurnIn
}

/// <summary>Something which the player did for a quest, and what came of it.</summary>
/// <param name="Quest">the quest</param>
/// <param name="Step">of it</param>
/// <param name="Trigger">what the player did: the first time, or the first one which got credit for the quest</param>
/// <param name="FromMs">of the scene of the trigger</param>
/// <param name="ToMs">of the scene of the trigger</param>
/// <param name="Why">it is for this quest</param>
public sealed record QuestScene(uint Quest, QuestStep Step, SniffEvent Trigger, long FromMs, long ToMs, string Why)
{
    /// <summary>Who takes part, of all the times</summary>
    public HashSet<string> Actors { get; } = [];
    /// <summary>Who takes part in the scene of the trigger, the ones who speak before the others. Empty = nothing came of it</summary>
    public IReadOnlyList<string> FirstActors { get; init; } = [];
    /// <summary>The packets of all the times, the ones of the trigger first</summary>
    public List<(int From, int To)> Ranges { get; } = [];
    /// <summary>How often the player did it, also when nobody answered</summary>
    public int Times { get; init; } = 1;
    /// <summary>null = the player gets on nothing</summary>
    public PlayerRide? Ride { get; init; }
}

/// <summary>The player sits in what it clicked, or in what that summons, and often does all of the objective from there.</summary>
/// <param name="Vehicle">the guid of it</param>
/// <param name="OnPacket">when the player gets on it</param>
/// <param name="FromMs">the same</param>
/// <param name="ToMs">when the player leaves it. null = nothing tells that, some clients don't</param>
/// <param name="Casts">the spells which come from the vehicle in that time</param>
/// <param name="Credits">which the quests get in that time</param>
public sealed record PlayerRide(string Vehicle, int OnPacket, long FromMs, long? ToMs, IReadOnlyDictionary<uint, int> Casts, IReadOnlyDictionary<uint, int> Credits)
{
    /// <summary>A credit so soon can still be of what the player did before.</summary>
    private const int JustBoardedMs = 1500;

    /// <summary>It puts the player on the vehicle that soon.</summary>
    private const int BoardsAfterMs = 3000;

    /// <param name="events">in the order of time</param>
    /// <param name="deed">of the player</param>
    /// <param name="player">its guid. null = unknown, then only the clicked thing itself counts</param>
    /// <returns>null = the player doesn't get on anything</returns>
    public static PlayerRide? Of(IReadOnlyList<SniffEvent> events, SniffEvent deed, string? player)
    {
        int i = events.FirstAt(deed.TimeMs);
        while (i < events.Count && events[i].TimeMs <= deed.TimeMs + BoardsAfterMs && !IsBoarding(events[i]))
            ++i;
        if (i >= events.Count || !IsBoarding(events[i]) || events[i] is not { Target: { } vehicle } on)
            return null;
        var (casts, credits) = (new Dictionary<uint, int>(), new Dictionary<uint, int>());
        long? end = null;
        // (one of them holds the player on the seat)
        var boardingAuras = AurasOfMoment(on.TimeMs, SniffEventType.AuraApplied).ToHashSet();
        for (++i; i < events.Count; ++i)
        {
            var e = events[i];
            var isLeft = e.Guid == on.Guid && (e.Type == SniffEventType.VehicleExit || e.Type == SniffEventType.VehicleEnter && LosesSeat(e.TimeMs))
                         || e.Guid == vehicle && e.Type == SniffEventType.Despawn;
            if (isLeft)
                end = e.TimeMs;
            // (it is out of sight or the player sits on something else: that one was left before)
            if (isLeft || e.Guid == on.Guid && e.Type == SniffEventType.VehicleEnter || e.Guid == vehicle && e.Type == SniffEventType.OutOfRange)
                break;
            if (e is { Type: SniffEventType.SpellCast, Spell: { } spell } && e.Guid == vehicle)
                casts[spell] = casts.GetValueOrDefault(spell) + 1;
            else if (e is { Type: SniffEventType.QuestKillCredit or SniffEventType.QuestPlaceExplored or SniffEventType.QuestObjectivesComplete, Quest: { } quest }
                     // (who was freed on foot right before it speaks to the player then)
                     && (e.TimeMs - on.TimeMs > JustBoardedMs || (KillCredits.FindThankful(e, events) ?? vehicle) == vehicle))
                credits[quest] = credits.GetValueOrDefault(quest) + (e.Type == SniffEventType.QuestKillCredit ? 1 : 0);
        }
        return new PlayerRide(vehicle, on.Packet, on.TimeMs, end, casts, credits);

        // (back on the ship on which it was before: the end of the ride is not told)
        bool LosesSeat(long timeMs) => AurasOfMoment(timeMs, SniffEventType.AuraRemoved).Any(boardingAuras.Contains);

        IEnumerable<uint> AurasOfMoment(long timeMs, SniffEventType type) =>
            events.Skip(events.FirstAt(timeMs - SceneBuilder.SameMomentMs)).TakeWhile(e => e.TimeMs <= timeMs + SceneBuilder.SameMomentMs).Where(e => e.Guid == on.Guid && e.Type == type).Select(e => e.Spell).OfType<uint>();

        bool IsBoarding(SniffEvent e) => e is { Type: SniffEventType.VehicleEnter, ObjectType: UniversalHighGuid.Player, Target: not null }
            && (player != null ? e.Guid == player : deed.Type == SniffEventType.PlayerSpellClick && e.Target == deed.Guid);
    }
}

/// <summary>Finds what the player did for each quest of a sniff.</summary>
/// <param name="events">in the order of time</param>
/// <param name="findScene">what belongs to an action of the player, null = nothing came of it</param>
/// <param name="player">the guid of the player, null = unknown</param>
public sealed class QuestScenes(IReadOnlyList<SniffEvent> events, Func<SniffEvent, RelatedScene?> findScene, string? player = null)
{
    /// <summary>The credit for an objective comes that long after the end of its scene.</summary>
    private const int CreditAfterMs = 5000;
    /// <summary>What a quest unlocks is unlocked that soon after it was accepted.</summary>
    private const int UnlockAfterMs = 1500;

    /// <summary>Summons for a step come that soon.</summary>
    private const int SummonAfterMs = 3000;

    /// <summary>What begins so long before a step is no answer to it.</summary>
    private const int WaitsForItMs = 5000;

    private readonly record struct Taken(long From, long To);

    private readonly Dictionary<uint, Taken> quests = FindQuests(events);

    /// <summary>All quests which the player had, the first ones first.</summary>
    public IEnumerable<uint> Quests => quests.OrderBy(q => q.Value.From == long.MinValue ? q.Value.To : q.Value.From).Select(q => q.Key);

    private static Dictionary<uint, Taken> FindQuests(IReadOnlyList<SniffEvent> events)
    {
        var quests = new Dictionary<uint, Taken>();
        foreach (var e in events)
        {
            if (e.Quest is not { } quest)
                continue;
            if (e.Type == SniffEventType.QuestAccept)
                quests[quest] = new Taken(e.TimeMs, long.MaxValue);
            // (without an accept the player had it before the sniff began)
            else if (e.Type is SniffEventType.QuestReward or SniffEventType.QuestFailed)
                quests[quest] = new Taken(quests.TryGetValue(quest, out var taken) ? taken.From : long.MinValue, e.TimeMs);
            else if (e.Type is SniffEventType.QuestKillCredit or SniffEventType.QuestPlaceExplored or SniffEventType.QuestObjectivesComplete)
                quests.TryAdd(quest, new Taken(long.MinValue, long.MaxValue));
        }
        return quests;
    }

    private readonly record struct Step(uint Quest, QuestStep Kind, SniffEvent Trigger, RelatedScene? Scene, string Why, PlayerRide? Ride = null);

    /// <summary>In the order of time, the same thing done several times only once.</summary>
    public List<QuestScene> Find()
    {
        var steps = FindSteps();
        JoinScenes(steps);
        var result = new List<QuestScene>();
        // quests are turned in and accepted right after each other: the scene is of the last one before it begins
        var owners = steps.Where(s => s.Scene != null).GroupBy(s => FindBeginning(s.Scene!, steps)).Where(same => same.Key != null)
            .ToDictionary(same => same.Key!.Value, same => (same.LastOrDefault(s => s.Trigger.Packet <= same.Key) is { Trigger: not null } last ? last : same.First()).Trigger);
        foreach (var step in steps)
        {
            var isOfOther = step.Scene is { } scene && FindBeginning(scene, steps) is { } beginning && !IsSameAction(owners[beginning], step.Trigger);
            Add(result, step.Quest, step.Kind, step.Trigger, isOfOther ? null : step.Scene, step.Why, step.Ride);
        }
        return [.. result.Select(scene => scene.Step == QuestStep.Action ? scene with { Times = CountOf(scene) } : scene)];
    }

    private int CountOf(QuestScene scene) => Math.Max(scene.Ranges.Count, events.Count(e => IsSame(e, scene.Trigger) && IsOn(quests[scene.Quest], e.TimeMs)));

    /// <summary>The player waits until everybody has spoken and turns the quest in then: who came long before that belongs to what the player did before.</summary>
    private void JoinScenes(List<Step> steps)
    {
        for (int i = 0; i < steps.Count; ++i)
        {
            if (steps[i] is not { Kind: not QuestStep.Action, Scene: { } scene } step || FindBeginning(scene, steps) is not { } beginning
                || step.Trigger.TimeMs - events[events.FirstOfPacket(beginning)].TimeMs <= WaitsForItMs)
                continue;
            var earlier = steps.FindLastIndex(i, other => other.Quest == step.Quest && other.Kind == QuestStep.Action && other.Scene is { } known
                && other.Trigger.Packet < beginning && known.ToPacket >= beginning);
            if (earlier < 0)
                continue;
            var first = steps[earlier].Scene!;
            steps[earlier] = steps[earlier] with
            {
                Scene = new RelatedScene
                {
                    FromPacket = first.FromPacket, ToPacket = Math.Max(first.ToPacket, Math.Min(scene.ToPacket, step.Trigger.Packet)), TriggerPacket = first.TriggerPacket,
                    Actors = [.. first.Actors.Union(scene.Actors)], Packets = [.. first.Packets.Union(scene.Packets).Order()]
                }
            };
            steps[i] = step with { Scene = null };
        }
    }

    /// <summary>An item which is used on an object is told twice, and the player can do the same again before the scene is over.</summary>
    private static bool IsSameAction(SniffEvent a, SniffEvent b) => a.TimeMs == b.TimeMs || a.Quest == null && IsSame(a, b);

    /// <summary>The packet in which somebody comes, speaks or sets off. (a gesture is an answer to a click, and no scene)</summary>
    /// <param name="scene">to look into</param>
    /// <param name="steps">what the player did</param>
    private int? FindBeginning(RelatedScene scene, List<Step> steps)
    {
        int? first = null;
        for (int i = events.FirstOfPacket(scene.FromPacket); i < events.Count && events[i].Packet <= scene.ToPacket; ++i)
        {
            var e = events[i];
            if (e.Guid == null || !scene.Actors.Contains(e.Guid))
                continue;
            // who is summoned right after a step tells more than somebody who spoke before
            if (e.Type == SniffEventType.Spawn && steps.Exists(s => s.Trigger.Packet < e.Packet && s.Trigger.Packet >= scene.FromPacket && e.TimeMs - s.Trigger.TimeMs <= SummonAfterMs))
                return e.Packet;
            if (first == null && (e.Type is SniffEventType.Chat or SniffEventType.Spawn or SniffEventType.VehicleEnter || StoryFacts.IsLongMove(e)))
                first = e.Packet;
        }
        return first;
    }

    private List<Step> FindSteps()
    {
        var steps = new List<Step>();
        foreach (var e in events)
        {
            QuestStep? kind = e.Type switch
            {
                SniffEventType.QuestAccept => QuestStep.Accept,
                SniffEventType.QuestReward => QuestStep.TurnIn,
                SniffEventType.PlayerSpellClick or SniffEventType.PlayerUseGameobject or SniffEventType.PlayerUseItem or SniffEventType.GossipSelect or SniffEventType.PlayerEnterAreatrigger => QuestStep.Action,
                _ => null
            };
            if (kind is not { } known)
                continue;
            if (known != QuestStep.Action)
            {
                if (e.Quest is { } own)
                    steps.Add(new Step(own, known, e, findScene(e), "", known == QuestStep.Accept ? PlayerRide.Of(events, e, player) : null));
            }
            // nobody reacts to most of what the player clicks
            else if (!IsUseOfObject(e) && quests.Values.Any(q => IsOn(q, e.TimeMs)))
            {
                var ride = PlayerRide.Of(events, e, player);
                var scene = findScene(e);
                if (scene is not { Actors.Count: > 0 })
                    scene = ride == null ? CreditOf(e) : new RelatedScene { FromPacket = e.Packet, ToPacket = ride.OnPacket, TriggerPacket = e.Packet, Actors = [ride.Vehicle], Packets = [e.Packet, ride.OnPacket] };
                if (scene != null && FindQuest(e, scene, ride) is var (quest, why))
                    steps.Add(new Step(quest, known, e, scene, why, ride));
            }
        }
        return steps;
    }

    /// <summary>Nobody has to react to an area trigger: a script gives the credit at once.</summary>
    /// <returns>null = it gives none</returns>
    private RelatedScene? CreditOf(SniffEvent areaTrigger)
    {
        if (areaTrigger.Type != SniffEventType.PlayerEnterAreatrigger)
            return null;
        for (int i = events.FirstAt(areaTrigger.TimeMs); i < events.Count && events[i].TimeMs <= areaTrigger.TimeMs + CreditAtOnceMs; ++i)
            if (events[i] is { Type: SniffEventType.QuestKillCredit or SniffEventType.QuestPlaceExplored or SniffEventType.QuestObjectivesComplete } credit && credit.Packet > areaTrigger.Packet)
                return new RelatedScene { FromPacket = areaTrigger.Packet, ToPacket = credit.Packet, TriggerPacket = areaTrigger.Packet, Actors = [], Packets = [areaTrigger.Packet, credit.Packet] };
        return null;
    }

    /// <summary>An object which casts its spell with the hands of the player is told twice, first as an item: the object says more.</summary>
    private bool IsUseOfObject(SniffEvent use)
    {
        if (use.Type != SniffEventType.PlayerUseItem)
            return false;
        for (int i = events.FirstAt(use.TimeMs); i < events.Count && events[i].TimeMs == use.TimeMs; ++i)
            if (events[i].Type == SniffEventType.PlayerUseGameobject && events[i].Packet - use.Packet is 0 or 1)
                return true;
        return false;
    }

    private static bool IsOn(Taken quest, long time) => quest.From <= time && time <= quest.To;

    private (uint Quest, string Why)? FindQuest(SniffEvent action, RelatedScene scene, PlayerRide? ride)
    {
        if (ride?.Credits.Keys.ToList() is [var ridden])
            return (ridden, "it got credit while the player was on it");
        var (_, to) = TimeOf(scene, action);
        uint? credited = null;
        for (int i = events.FirstAt(action.TimeMs); i < events.Count && events[i].TimeMs <= to + CreditAfterMs; ++i)
            if (events[i] is { Type: SniffEventType.QuestKillCredit or SniffEventType.QuestPlaceExplored or SniffEventType.QuestObjectivesComplete, Quest: { } quest } && !IsOfAnotherKill(i, scene) && !IsOfItemOfAnother(i, action) && !IsOfClickAfter(i, action))
            {
                // two quests at once: it can be for either
                if (credited is { } other && other != quest)
                    return null;
                credited = quest;
            }
        if (credited is { } sure)
            return (sure, "the quest got credit for it");
        if (action.Entry is { } entry && ClickQuest.Find([events], entry) is { Quest: var unlocks } && quests.ContainsKey(unlocks))
            return (unlocks, "it can be clicked only since the quest was accepted");
        if (!action.IsOfService && quests.Where(q => IsOn(q.Value, action.TimeMs)).Select(q => q.Key).Take(2).ToList() is [var only])
            return (only, "the only quest which the player had then");
        return null;
    }

    /// <summary>The credit for an area trigger comes that soon.</summary>
    private const int CreditAtOnceMs = 700;

    /// <summary>The credit of a kill comes that soon.</summary>
    private const int AfterDeathMs = 100;

    /// <summary>Somebody who has nothing to do with the scene dies in the moment of the credit.</summary>
    /// <param name="credit">the index of its event</param>
    /// <param name="scene">of what the player did</param>
    private bool IsOfAnotherKill(int credit, RelatedScene scene)
    {
        var isOfOther = false;
        for (int i = events.FirstAt(events[credit].TimeMs - AfterDeathMs); i < events.Count && events[i].TimeMs <= events[credit].TimeMs; ++i)
            if (events[i] is { Type: SniffEventType.Death, IsOfCreature: true, Guid: { } dead })
            {
                if (scene.Actors.Contains(dead))
                    return false;
                isOfOther = true;
            }
        return isOfOther;
    }

    /// <summary>The player walks into an area, and gets the credit for what it does there.</summary>
    /// <param name="credit">the index of its event</param>
    /// <param name="action">of the player</param>
    private bool IsOfClickAfter(int credit, SniffEvent action)
    {
        if (action.Type != SniffEventType.PlayerEnterAreatrigger)
            return false;
        for (int i = credit - 1; i >= 0 && events[i].Packet > action.Packet && events[credit].TimeMs - events[i].TimeMs <= CreditAtOnceMs; --i)
            if (events[i].Type is SniffEventType.PlayerSpellClick or SniffEventType.PlayerUseGameobject or SniffEventType.PlayerUseItem or SniffEventType.GossipSelect)
                return true;
        return false;
    }

    /// <summary>The last item comes that soon after what gives it.</summary>
    private const int ItemAfterMs = 1500;

    /// <summary>The quest is complete with an item which the player gets for something that it did later.</summary>
    /// <param name="credit">the index of its event</param>
    /// <param name="action">of the player</param>
    private bool IsOfItemOfAnother(int credit, SniffEvent action)
    {
        var (done, hasItem) = (events[credit], false);
        if (done.Type != SniffEventType.QuestObjectivesComplete)
            return false;
        for (int i = credit - 1; i >= 0 && events[i].TimeMs > action.TimeMs && done.TimeMs - events[i].TimeMs <= ItemAfterMs; --i)
        {
            hasItem |= events[i].Type == SniffEventType.ItemReceived && done.TimeMs - events[i].TimeMs <= AfterDeathMs;
            if (hasItem && events[i].Type is (SniffEventType.PlayerSpellClick or SniffEventType.GossipSelect) && !IsSame(events[i], action))
                return true;
        }
        return false;
    }

    private (long From, long To) TimeOf(RelatedScene scene, SniffEvent trigger)
    {
        int first = events.FirstOfPacket(scene.FromPacket), last = events.FirstOfPacket(scene.ToPacket);
        return (first < events.Count ? Math.Min(events[first].TimeMs, trigger.TimeMs) : trigger.TimeMs, last < events.Count ? Math.Max(events[last].TimeMs, trigger.TimeMs) : trigger.TimeMs);
    }

    private void Add(List<QuestScene> result, uint quest, QuestStep step, SniffEvent trigger, RelatedScene? scene, string why, PlayerRide? ride)
    {
        var range = scene == null ? (From: trigger.Packet, To: trigger.Packet) : (From: scene.FromPacket, To: scene.ToPacket);
        // an item which is used on an object is one action, told twice; and the objects of an objective are used one after another
        var known = step != QuestStep.Action ? -1 : result.FindIndex(r => r.Quest == quest && r.Step == step && (r.Ranges.Contains(range) || IsSame(r.Trigger, trigger)));
        var same = known < 0 ? null : result[known];
        if (same == null)
        {
            var (from, to) = scene == null ? (trigger.TimeMs, trigger.TimeMs) : TimeOf(scene, trigger);
            result.Add(same = new QuestScene(quest, step, trigger, from, to, why) { FirstActors = [.. scene?.Actors ?? []], Ride = ride });
        }
        // the player gave up before: that one has not all of the scene (a click in the middle of it changes nothing)
        else if (scene != null && (scene.FromPacket > same.Trigger.Packet || ride != null && ride.OnPacket != same.Ride?.OnPacket) && !HasCredit(same.Trigger, quest) && HasCredit(trigger, quest))
        {
            var (from, to) = TimeOf(scene, trigger);
            result[known] = same = same with { Trigger = trigger, FromMs = from, ToMs = to, FirstActors = [.. scene.Actors], Ride = ride };
            range.From = Math.Max(range.From, trigger.Packet);
            same.Ranges.Insert(0, range);
        }
        if (!same.Ranges.Contains(range))
            same.Ranges.Add(range);
        if (scene != null)
            same.Actors.UnionWith(scene.Actors);
        if (trigger.Guid != null)
            same.Actors.Add(trigger.Guid);
        if (ride != null)
            same.Actors.Add(ride.Vehicle);
    }

    /// <summary>The quest goes on before the player does the same once more.</summary>
    private bool HasCredit(SniffEvent trigger, uint quest)
    {
        for (int i = events.FirstAt(trigger.TimeMs); i < events.Count && !(events[i].TimeMs > trigger.TimeMs && IsSame(events[i], trigger)); ++i)
            if (events[i].Quest == quest)
                switch (events[i].Type)
                {
                    case SniffEventType.QuestKillCredit or SniffEventType.QuestPlaceExplored or SniffEventType.QuestObjectivesComplete:
                        return true;
                    case SniffEventType.QuestReward or SniffEventType.QuestFailed:
                        return false;
                }
        return false;
    }

    /// <summary>The player does the same thing at both times.</summary>
    internal static bool IsSame(SniffEvent a, SniffEvent b) => a.Type == b.Type && a.Entry == b.Entry && a.Spell == b.Spell && a.Id == b.Id && a.OptionId == b.OptionId;
}
