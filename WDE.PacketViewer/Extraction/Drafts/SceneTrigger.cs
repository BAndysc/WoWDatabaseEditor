using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

public enum SceneTriggerKind
{
    Spawn,
    QuestAccept,
    QuestReward,
    GossipSelect,
    UseItem,
    UseGameObject,
    SpellClick,
    /// <summary>The player waves, bows... at the creature.</summary>
    TextEmote,
    AreaTrigger,
    /// <summary>Only of scripts: a fight begins with it, but what comes then is no scene for a draft.</summary>
    Aggro,
    /// <summary>In a scene: the main actor dies, and says something then.</summary>
    Death,
    /// <summary>Only of scripts: the player begins to talk to it.</summary>
    GossipHello,
    /// <summary>It has little health. In a scene: it gives up in a fight instead of dying.</summary>
    LowHealth,
    /// <summary>Only of scripts: the player casts a spell which sends their event.</summary>
    SpellEvent,
    /// <summary>Only of scripts: somebody gets on it.</summary>
    Boarding
}

/// <summary>A script summons the main actor of a scene after something which the player did.</summary>
/// <param name="Cause">what the player did</param>
/// <param name="Event">which the spell of the used item sends, null = another cause</param>
/// <param name="Step">the summon, or the cast of the player which does it: its time counts from the cause</param>
public sealed record SceneSummon(SceneTrigger Cause, uint? Event, SceneStep Step)
{
    /// <summary>The script only makes the player cast the spell which summons it.</summary>
    public bool IsCastOfPlayer => Step.Kind == SceneStepKind.PlayerCast;
}

/// <summary>What happened right before a scene, so what probably starts it.</summary>
public sealed record SceneTrigger
{
    /// <summary>The scene starts that long after it.</summary>
    public const int MaxDelay = 5000;

    /// <summary>A script answers to the spell of a player at once.</summary>
    internal const int MaxAnswerMs = 500;

    public required SceneTriggerKind Kind { get; init; }
    /// <summary>The quest, the gossip menu, the spell of the item, the text emote or the area trigger.</summary>
    public required uint Id { get; init; }
    public uint Option { get; init; }
    /// <summary>Of the option of the gossip menu, null = not known.</summary>
    public string? OptionText { get; init; }
    /// <summary>The only quest for which the player gets something in the scene, null = none or several.</summary>
    public uint? Quest { get; init; }
    /// <summary>The quest giver, the creature of the gossip, what was clicked or spawned. Null = unknown.</summary>
    public uint? Entry { get; init; }
    public bool IsGameObject { get; init; }
    /// <summary>The one of <see cref="Entry"/>, null = the packet has none.</summary>
    public string? Guid { get; init; }
    /// <summary>How far away from the main actor it happens, in yards. null = not known.</summary>
    public float? FromMain { get; init; }
    /// <summary>In which the script of the trigger has to look for the main actor.</summary>
    public int SearchDistance => SceneStep.SearchFor(FromMain);
    /// <summary>The window of the gossip closes when the option is selected.</summary>
    public bool ClosesGossip { get; init; }
    public required long TimeMs { get; init; }
    public required string Description { get; init; }
    /// <summary>The description without what happened before a spawn.</summary>
    public string Cause => Kind == SceneTriggerKind.Spawn && Entry is { } entry ? DescribeSpawn(entry) : Description;
    /// <summary>The same for all starts which are the same deed: a creature can show an option in several menus.</summary>
    public string Deed => Kind == SceneTriggerKind.GossipSelect && OptionText is { Length: > 0 } option ? $"{Entry} {option}" : Cause;
    private static string DescribeSpawn(uint? entry) => $"{entry} is spawned";
    /// <summary>Also what happened before a spawn is the same.</summary>
    public bool IsSameAs(SceneTrigger other) => Kind == SceneTriggerKind.GossipSelect ? Deed == other.Deed : Description == other.Description;
    /// <summary>From it to the first step of the scene. Negative = something else happened before it.</summary>
    public long DelayMs { get; init; }
    /// <summary>The spell of the item was cast on the main actor.</summary>
    public bool HitsMainActor { get; init; }
    /// <summary>Something which the player controls casts it: that is who the script gets, and not the player.</summary>
    public bool IsOfVehicle { get; init; }
    /// <summary>In percent, the most health it has at such a start.</summary>
    public int HealthPct { get; init; }
    /// <summary>The creature which is hit only answers while it has this aura, null = always</summary>
    public uint? WhileAura { get; init; }
    /// <summary>The main actor is a summon, of anybody.</summary>
    public bool IsOfSummon { get; init; }
    /// <summary>The main actor is in the database: its spawn is a respawn, and nobody summons it.</summary>
    public bool IsOfDatabaseSpawn { get; init; }
    /// <summary>The main actor is a summon of the player.</summary>
    public bool SummonedByPlayer { get; init; }

    /// <summary>Of a spawn: the last thing the player did before it.</summary>
    public SceneTrigger? Before { get; init; }
    /// <summary>Of a spawn: null = a spell or the database spawns it, or it is not known what does.</summary>
    public SceneSummon? Summon { get; init; }

    /// <summary>An event of the creature starts the scene, and the player made it happen.</summary>
    public bool IsPlayerTheSource(uint mainEntry) => Kind == SceneTriggerKind.Spawn && Entry == mainEntry && SummonedByPlayer
        || Kind == SceneTriggerKind.UseItem && HitsMainActor && !IsOfVehicle || Kind == SceneTriggerKind.TextEmote && Entry == mainEntry || Kind == SceneTriggerKind.LowHealth || Kind == SceneTriggerKind.Death && Entry == mainEntry;

    /// <summary>With so many other deaths one before a scene is no wonder.</summary>
    private const int ManyDeaths = 5;

    /// <summary>Of a death: how many others of the entry died at other times.</summary>
    /// <returns>0 = too few to call it a coincidence</returns>
    public int CountOtherDeaths(IReadOnlyList<SniffEvent> events) =>
        events.Count(e => e is { Type: SniffEventType.Death, IsOfCreature: true } && e.Entry == Entry) - 1 is >= ManyDeaths and var others ? others : 0;

    /// <summary>It is clear that it has to do with the creatures. Otherwise it can be a coincidence: the player does something all the time.</summary>
    public async Task<bool> IsAbout(IReadOnlyCollection<uint> entries, IDatabaseProvider database)
    {
        if (Kind is SceneTriggerKind.Spawn or SceneTriggerKind.LowHealth || HitsMainActor || !IsGameObject && Entry is { } entry && entries.Contains(entry))
            return true;
        // the packet has no quest giver
        return Entry == null && Kind switch
        {
            SceneTriggerKind.QuestAccept => HasOneOf(await database.GetQuestStarters(Id)),
            SceneTriggerKind.QuestReward => HasOneOf(await database.GetQuestEnders(Id)),
            _ => false
        };

        bool HasOneOf(IReadOnlyList<IQuestRelation> relations) => relations.Any(r => r.Type == QuestRelationObjectType.Creature && entries.Contains(r.Entry));
    }

    /// <summary>The server needs no longer for its answer to an area trigger.</summary>
    private const int AnswerMs = 250;

    /// <summary>The player enters it and at the same moment something happens to the player: that is no coincidence.</summary>
    public bool IsAnsweredAtOnce(IEnumerable<SceneStep> steps, long sceneStart) => Kind == SceneTriggerKind.AreaTrigger &&
        steps.Any(s => (s.TargetsPlayer || s.Kind == SceneStepKind.KillCredit) && sceneStart + s.Time - TimeMs is >= 0 and <= AnswerMs);

    /// <summary>The last thing the player did before the start, or the spawn of the main actor.</summary>
    /// <param name="events">of the sniff, in the order of time</param>
    /// <param name="mainActor">the guid</param>
    /// <param name="actors">all of the scene</param>
    /// <param name="start">of the scene</param>
    /// <param name="isFarAway">an area trigger is so far away from the main actor that it can't start anything there</param>
    public static SceneTrigger? Find(IReadOnlyList<SniffEvent> events, string mainActor, IReadOnlySet<string> actors, long start, Predicate<SniffEvent>? isFarAway = null)
    {
        if (FindSurrender(events, mainActor, start) is { } surrender)
            return surrender;
        if (FindDeath(events, mainActor, start) is { } death)
            return death;
        SceneTrigger? spawn = null, otherSpawn = null, action = null, beforeObject = null, talk = null;
        SniffEvent? killed = null, hit = null;
        string? usedObject = null;
        var (isOfOtherActor, isAnswered) = (false, false);
        for (int i = events.FirstAt(start - MaxDelay); i < events.Count && events[i].TimeMs <= start; ++i)
        {
            var e = events[i];
            if (e is { Type: SniffEventType.Death, IsOfCreature: true, Guid: { } dead } && !actors.Contains(dead) && start - e.TimeMs <= MaxAnswerMs)
                killed = e;
            if (IsSpellOfPlayer(e) && e.IsOn(mainActor))
                hit = e;
            isAnswered |= e.Guid == mainActor && SceneBuilder.IsStep(e);
            if (e.Type == SniffEventType.PlayerEnterAreatrigger && isFarAway?.Invoke(e) == true)
                continue;
            if (Of(e) is not { } found)
            {
                // it was only opened for what is in it
                if (e.Type == SniffEventType.Loot && usedObject != null && e.Guid == usedObject && action?.Kind == SceneTriggerKind.UseGameObject)
                    (action, usedObject) = (beforeObject, null);
                if (action is { Kind: SceneTriggerKind.UseItem } item && e.Spell == item.Id && e.Type is SniffEventType.SpellCast && e.IsOn(mainActor))
                    action = item with { HitsMainActor = true, TimeMs = e.TimeMs }; // the event of the script comes with the hit
            }
            else if (found.Kind == SceneTriggerKind.TextEmote && (e.Guid == null || e.Guid != mainActor && !actors.Contains(e.Guid)))
                continue; // only the one at whom it is done knows it
            else if (action is { Kind: SceneTriggerKind.QuestReward } reward && IsOfferedAfter(events, i, reward))
                continue; // the client took the next quest by itself, what comes now is still for the one before
            else if (found.Kind != SceneTriggerKind.Spawn)
            {
                if (found.Kind == SceneTriggerKind.UseGameObject)
                    (beforeObject, usedObject) = (action, e.Guid);
                // the actor did not answer what the player did with it yet, and this is for something else
                if (action is not null && !isAnswered && (action.HitsMainActor || action.Guid == mainActor) && e.Guid != mainActor && found.Kind is (SceneTriggerKind.UseGameObject or SceneTriggerKind.SpellClick)
                    && !(e.Guid != null && actors.Contains(e.Guid)))
                    continue;
                isAnswered = false;
                if (found.Kind is SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward or SceneTriggerKind.GossipSelect && e.Guid == mainActor)
                    talk = found;
                // both at once: the one which starts the scene does it every time
                if (!(found.Kind == SceneTriggerKind.UseGameObject && action is { Kind: SceneTriggerKind.AreaTrigger } area && StartsItAgain(events, area, mainActor, start)))
                    (action, isOfOtherActor) = (found, e.Guid != null && e.Guid != mainActor && actors.Contains(e.Guid));
            }
            else if (e.Guid == mainActor)
                spawn = found;
            else if (e.Guid != null && actors.Contains(e.Guid))
                otherSpawn = found;
        }
        // (the actor which the player talked to is there already, it brings the main one)
        if (!isOfOtherActor)
            spawn ??= FindLateSpawn(events, mainActor, start);
        // the object casts it, and the actor waits for that hit
        if (action is { Kind: SceneTriggerKind.UseGameObject } clicked && hit != null && hit.TimeMs - clicked.TimeMs is >= 0 and <= MaxAnswerMs && start - hit.TimeMs <= MaxAnswerMs)
            action = OfHit(hit) with { Entry = clicked.Entry, IsGameObject = true, Description = $"{clicked.Description}, which makes the player cast {hit.Spell} on the main actor" };
        if (action is { Kind: SceneTriggerKind.UseItem, HitsMainActor: false } used)
            // (the player used the item on somebody else once more)
            action = FindLateHit(events, used, mainActor, start) ?? (hit?.Spell == used.Id ? used with { HitsMainActor = true, TimeMs = hit.TimeMs } : used);
        if (action is { Kind: SceneTriggerKind.UseItem, HitsMainActor: true } channel && hit != null && hit.Spell != channel.Id && start - hit.TimeMs <= MaxAnswerMs && EndsWith(events, channel.Id, mainActor, hit))
            action = OfHit(hit) with { Description = $"{channel.Description}, and in the end the player casts {hit.Spell} on the main actor" };
        // (the player goes on with the quest while the actor still answers)
        if (talk != null && action is { Kind: SceneTriggerKind.UseItem, HitsMainActor: false } next && IsAimedAtOthers(events, next, actors))
            action = talk;
        // (what the player used before is somewhere else, and this one is hit)
        if (spawn == null && hit != null && start - hit.TimeMs <= MaxAnswerMs && action is { HitsMainActor: false } earlier && earlier.TimeMs <= hit.TimeMs && earlier.Guid != mainActor && !isOfOtherActor
            && earlier.Kind is (SceneTriggerKind.UseItem or SceneTriggerKind.UseGameObject) && FindSpell(events, mainActor, start) is { } spell)
            return spell;
        // (the same shot kills others)
        if (spawn == null && killed != null && action == null && FindSpell(events, mainActor, start) is { HitsMainActor: true } shot)
            return shot;
        // e.g. the player shoots again and again, but the scene comes when the enemy is dead. Or the player asked that one for a fight
        if (spawn == null && killed != null && (action == null || action.Guid != mainActor && !isOfOtherActor && start - action.TimeMs > MaxAnswerMs && (action.IsOf(killed)
            || action is { Kind: SceneTriggerKind.UseItem or SceneTriggerKind.UseGameObject or SceneTriggerKind.SpellClick, HitsMainActor: false })))
            return OfDeath(killed);
        if (spawn != null && FindBefore(events, spawn.TimeMs) is { } before)
            return spawn with { Description = $"{spawn.Description} ({before.Description})", Before = before };
        if (spawn != null && action != null)
            return spawn with { Description = $"{spawn.Description} ({action.Description})" };
        return spawn ?? action ?? otherSpawn ?? FindSpell(events, mainActor, start) ?? FindDeathOfSomebody(events, mainActor, start) ?? FindEarlySpawn(events, mainActor, start);
    }

    /// <summary>The window of the quest came right with the reward of another one, and it is accepted as soon as it opens: nobody did that.</summary>
    /// <param name="events">of the sniff</param>
    /// <param name="index">of the event which takes the quest</param>
    /// <param name="reward">of the quest before</param>
    private static bool IsOfferedAfter(IReadOnlyList<SniffEvent> events, int index, SceneTrigger reward) =>
        events[index] is { Type: SniffEventType.QuestAccept } accept && accept.Guid == reward.Guid && accept.TimeMs - reward.TimeMs <= MaxAnswerMs &&
        index > 0 && events[index - 1] is { Type: SniffEventType.QuestDetails } details && details.Packet == accept.Packet && details.Quest == accept.Quest;

    /// <summary>The player channels the spell of an item, and only when it was not broken off another one comes at its end. (e.g. 52389 of quest 12686)</summary>
    private static bool EndsWith(IReadOnlyList<SniffEvent> events, uint channel, string mainActor, SniffEvent hit)
    {
        for (int i = events.FirstAt(hit.TimeMs - SceneBuilder.SameMomentMs); i < events.Count && events[i].TimeMs <= hit.TimeMs + SceneBuilder.SameMomentMs; ++i)
            if (events[i] is { Type: SniffEventType.AuraRemoved } end && end.Spell == channel && end.Guid == mainActor)
                return true;
        return false;
    }

    /// <summary>The last thing the player did before a spawn. The scene can begin long after both.</summary>
    internal static SceneTrigger? FindBefore(IReadOnlyList<SniffEvent> events, long spawnMs)
    {
        SceneTrigger? last = null;
        for (int i = events.FirstAt(spawnMs - MaxDelay); i < events.Count && events[i].TimeMs <= spawnMs; ++i)
            if (Of(events[i]) is { Kind: not SceneTriggerKind.Spawn } action)
                last = action;
        return last;
    }

    /// <summary>The player uses the item on a creature which has nothing to do with the scene.</summary>
    private static bool IsAimedAtOthers(IReadOnlyList<SniffEvent> events, SceneTrigger item, IReadOnlySet<string> actors)
    {
        for (int i = events.FirstAt(item.TimeMs); i < events.Count && events[i].TimeMs <= item.TimeMs + MaxAnswerMs; ++i)
            if (events[i] is { Type: SniffEventType.SpellCast or SniffEventType.SpellCastStart, ObjectType: UniversalHighGuid.Player, Target: { } target } cast && cast.Spell == item.Id)
                return target != cast.Guid && !actors.Contains(target);
        return false;
    }

    /// <summary>The spell of the item hits the main actor only after the start: what it did before the hit, without a word, does not belong to the scene.</summary>
    /// <returns>null = it does not hit it, or the main actor speaks already</returns>
    private static SceneTrigger? FindLateHit(IReadOnlyList<SniffEvent> events, SceneTrigger item, string mainActor, long start)
    {
        for (int i = events.FirstAt(start); i < events.Count && events[i].TimeMs <= item.TimeMs + MaxDelay; ++i)
            if (events[i] is { Type: SniffEventType.Chat } line && line.Guid == mainActor)
                return null;
            else if (IsSpellOfPlayer(events[i]) && events[i] is var hit && hit.Spell == item.Id && hit.IsOn(mainActor))
                return item with { HitsMainActor = true, TimeMs = hit.TimeMs };
        return null;
    }

    /// <summary>The main actor is dead when it does the first thing, and the event of the death comes at once.</summary>
    private static SceneTrigger? FindDeath(IReadOnlyList<SniffEvent> events, string mainActor, long start)
    {
        SniffEvent? death = null, own = null;
        for (int i = events.FirstAt(start - MaxAnswerMs); i < events.Count && events[i].TimeMs <= start + SceneBuilder.SameMomentMs; ++i)
            if (events[i] is var e && e.Guid == mainActor)
            {
                death = e.Type switch { SniffEventType.Death => e, SniffEventType.Spawn => null, _ => death };
                if (death == null && e is { Type: SniffEventType.SpellCast, HealthPct: >= FullHealth } && e.IsOn(mainActor))
                    own = e;
            }
        // (with full health it kills itself with that spell: its death is the end of the answer, not the start)
        return death == null || own != null && FindSpell(events, mainActor, own.TimeMs) != null ? null : OfDeath(death);
    }

    /// <summary>Somebody dies, the main actor turns to the body and speaks about it after a while.</summary>
    private static SceneTrigger? FindDeathOfSomebody(IReadOnlyList<SniffEvent> events, string mainActor, long start)
    {
        SniffEvent? watched = null;
        var died = new List<SniffEvent>();
        for (int i = events.FirstAt(start - MaxDelay); i < events.Count && events[i].TimeMs <= start; ++i)
        {
            var e = events[i];
            if (e is { Type: SniffEventType.Death, IsOfCreature: true } && e.Guid != mainActor)
                died.Add(e);
            else if (e.Type == SniffEventType.Turn && e.Guid == mainActor)
                watched = died.Find(death => death.Guid is { } dead && e.IsOn(dead)) ?? watched;
        }
        return watched == null ? null : OfDeath(watched);
    }

    private bool IsOf(SniffEvent dead) => !IsGameObject && Entry != null && Entry == dead.Entry;

    /// <summary>What comes at once after a death is of it, and not of what the player did long before. The same is true for a hit on the main actor.</summary>
    /// <param name="later">the start which was found for the first line, it comes after other steps. null = none</param>
    /// <param name="atFirstStep">the one of the first step</param>
    /// <param name="mainEntry">of the scene</param>
    internal static SceneTrigger? Closer(SceneTrigger? later, SceneTrigger? atFirstStep, uint mainEntry) =>
        later == null || atFirstStep is { HitsMainActor: true } && later is { HitsMainActor: false, Kind: not (SceneTriggerKind.Spawn or SceneTriggerKind.LowHealth or SceneTriggerKind.Death) }
            && later.TimeMs <= atFirstStep.TimeMs && (later.IsGameObject || later.Entry != mainEntry)
        || atFirstStep is { Kind: SceneTriggerKind.Death } death && death.Entry != mainEntry && later.TimeMs < death.TimeMs && later is { Kind: not (SceneTriggerKind.Spawn or SceneTriggerKind.LowHealth), HitsMainActor: false }
            && (later.IsGameObject || later.Entry != mainEntry) ? atFirstStep : later;

    /// <summary>The creature is there again.</summary>
    /// <param name="entry">of a creature with spawns in the database</param>
    internal static SceneTrigger OfDatabaseSpawn(uint entry) => new() { Kind = SceneTriggerKind.Spawn, Id = 0, Entry = entry, TimeMs = 0, IsOfDatabaseSpawn = true, Description = $"{entry} spawns" };

    /// <summary>Somebody dies, and that starts it.</summary>
    /// <param name="death">the event</param>
    internal static SceneTrigger OfDeath(SniffEvent death) =>
        new() { Kind = SceneTriggerKind.Death, Id = 0, Entry = death.Entry, Guid = death.Guid, TimeMs = death.TimeMs, Description = $"{death.Entry} dies" };

    /// <summary>The client is told about a new creature with the next update of the map, but its first line comes at once.</summary>
    private const int LateSpawnMs = 500;

    private static SceneTrigger? FindLateSpawn(IReadOnlyList<SniffEvent> events, string mainActor, long start)
    {
        for (int i = events.FirstAt(start); i < events.Count && events[i].TimeMs <= start + LateSpawnMs; ++i)
            if (events[i] is { Type: SniffEventType.Spawn } e && e.Guid == mainActor)
                return Of(e)! with { TimeMs = start };
        return null;
    }

    /// <summary>A script summons it, and it says its first line after a while.</summary>
    private const int LongestSilence = 40000;

    /// <summary>The main actor was summoned long before the start, and said nothing since then.</summary>
    private static SceneTrigger? FindEarlySpawn(IReadOnlyList<SniffEvent> events, string mainActor, long start)
    {
        SniffEvent? spawn = null;
        for (int i = events.FirstAt(start - LongestSilence); i < events.Count && events[i].TimeMs < start; ++i)
            if (events[i] is { Type: SniffEventType.Spawn or SniffEventType.Chat or SniffEventType.CombatEnter } e && e.Guid == mainActor)
                spawn = e.Type == SniffEventType.Spawn ? e : null;
        if (spawn == null)
            return null;
        var trigger = Of(spawn)!;
        return FindBefore(events, spawn.TimeMs) is { } before ? trigger with { Description = $"{trigger.Description} ({before.Description})", Before = before } : trigger;
    }

    /// <summary>With more health it does not give up, it changes its faction for another reason.</summary>
    internal const int BeatenHealth = 20;
    private const float FullHealth = 99;
    private const int HealthStep = 5;

    private const GameDefines.UnitFlags NotAttackable = GameDefines.UnitFlags.NonAttackable | GameDefines.UnitFlags.ImmuneToPc;

    /// <param name="flags">a change of unit flags</param>
    internal static bool IsAttackImpossible(SniffEvent flags) => ((GameDefines.UnitFlags)(flags.Id ?? 0) & NotAttackable) != 0;

    /// <summary>From now on players can't attack it, before they could.</summary>
    internal static bool StopsAttacks(SniffEvent flags) => IsAttackImpossible(flags) && ((GameDefines.UnitFlags)(long)(flags.OldValue ?? 0) & NotAttackable) == 0;

    private static bool IsEndOfAttacks(SniffEvent e) => e.Type == SniffEventType.FactionChanged || e.Type == SniffEventType.UnitFlagsChanged && StopsAttacks(e);

    /// <summary>Most never do: then nothing has to be known of the time before.</summary>
    private static bool MayGiveUp(IReadOnlyList<SniffEvent> events, string mainActor, long start)
    {
        for (int i = events.FirstAt(start - MaxAnswerMs); i < events.Count && events[i].TimeMs <= start + MaxAnswerMs; ++i)
            if (events[i].Guid == mainActor && IsEndOfAttacks(events[i]))
                return true;
        return false;
    }

    /// <summary>The main actor changes its faction in a fight or can't be attacked any more, with hardly any health left.</summary>
    private static SceneTrigger? FindSurrender(IReadOnlyList<SniffEvent> events, string mainActor, long start)
    {
        if (!MayGiveUp(events, mainActor, start))
            return null;
        SniffEvent? change = null;
        float? health = null;
        long? healthAt = null, healedAt = null;
        var fights = false;
        foreach (var e in events)
        {
            if (e.TimeMs > start + MaxAnswerMs)
                break;
            if (e.Guid != mainActor)
                continue;
            if (change == null && fights && e.TimeMs >= start - MaxAnswerMs && IsEndOfAttacks(e))
                change = e;
            if (change != null && change.TimeMs - healedAt <= SceneBuilder.SameMomentMs)
                return HealedUp(change);
            if (fights && IsHealedUp(e))
                healedAt = e.TimeMs;
            // (more than before: it got all of it back)
            if (change != null && e.HealthPct is { } left)
            {
                if (left > health)
                    break;
                return Surrender(change, left, LimitOf(left));
            }
            if (e.HealthPct != null)
                (health, healthAt) = (e.HealthPct, e.TimeMs);
            switch (e.Type)
            {
                case SniffEventType.CombatEnter:
                    fights = true;
                    break;
                case SniffEventType.CombatExit or SniffEventType.Death or SniffEventType.Spawn:
                    fights = false;
                    break;
            }
        }
        // the last hit came after what is known, unless that is of the same moment
        return change != null && health is { } before ? Surrender(change, before, change.TimeMs - healthAt <= SceneBuilder.SameMomentMs ? LimitOf(before) : 1) : null;

        static SceneTrigger HealedUp(SniffEvent change) => new()
        {
            Kind = SceneTriggerKind.LowHealth, Id = 0, Entry = change.Entry, TimeMs = change.TimeMs, HealthPct = 1,
            Description = $"{change.Entry} gives up in a fight and heals itself in the same moment (how much health it had left is not in the sniff)"
        };

        static SceneTrigger? Surrender(SniffEvent change, float health, int limit) => health > BeatenHealth ? null : new SceneTrigger
        {
            Kind = SceneTriggerKind.LowHealth, Id = 0, Entry = change.Entry, TimeMs = change.TimeMs, HealthPct = limit,
            Description = $"{change.Entry} gives up in a fight, its health was {health:0.#}%"
        };
    }

    /// <summary>It casts something on itself and has all of its health: when it gives up in that moment, the health before is not known.</summary>
    internal static bool IsHealedUp(SniffEvent e) => e is { Type: SniffEventType.SpellCast, HealthPct: >= FullHealth, InCombat: true, Guid: { } self } && e.IsOn(self);

    /// <summary>The event of the health comes there.</summary>
    private static int LimitOf(float health) => health <= 1 ? 1 : (int)MathF.Ceiling(health / HealthStep) * HealthStep;

    /// <summary>The first line of the scene is said once more, and the player entered the area trigger before that, too.</summary>
    private static bool StartsItAgain(IReadOnlyList<SniffEvent> events, SceneTrigger area, string mainActor, long start)
    {
        string? line = null;
        for (int i = events.FirstAt(start); i < events.Count && events[i].TimeMs <= start + SceneBuilder.SameMomentMs && line == null; ++i)
            if (events[i] is { Type: SniffEventType.Chat } said && said.Guid == mainActor)
                line = said.Text;
        if (string.IsNullOrEmpty(line))
            return false;
        SniffEvent? entered = null;
        foreach (var e in events)
            if (e.Type == SniffEventType.PlayerEnterAreatrigger && e.Id == area.Id)
                entered = e;
            else if (e.Type == SniffEventType.Chat && e.Text == line && Math.Abs(e.TimeMs - start) > MaxDelay && entered != null && e.TimeMs - entered.TimeMs <= MaxDelay)
                return true;
        return false;
    }

    /// <summary>A spell of a player on the main actor, right before it does the first thing.</summary>
    private static SceneTrigger? FindSpell(IReadOnlyList<SniffEvent> events, string mainActor, long line)
    {
        SniffEvent? spell = null, step = null;
        for (int i = events.FirstAt(line - MaxDelay); i < events.Count && events[i].TimeMs <= line; ++i)
        {
            var e = events[i];
            if ((IsSpellOfPlayer(e) || IsSpellOfVehicle(e, mainActor)) && e.IsOn(mainActor))
                (spell, step) = (e, null);
            else if (e.Guid == mainActor && SceneBuilder.IsStep(e))
                step ??= e;
        }
        if (spell == null || (step?.TimeMs ?? line) - spell.TimeMs > MaxAnswerMs)
            return null;
        // one of the hits of a fight, and not a spell which its script waits for
        if (HealthAfter(events, spell, mainActor) is { } health and <= BeatenHealth)
            return new SceneTrigger
            {
                Kind = SceneTriggerKind.LowHealth, Id = 0, Entry = EntryOf(events, spell, mainActor), TimeMs = spell.TimeMs, HealthPct = LimitOf(health), Description = $"the player beats it in a fight, its health was {health:0.#}%"
            };
        return OfHit(spell);
    }

    /// <param name="spell">which hits the main actor</param>
    internal static SceneTrigger OfHit(SniffEvent spell) => new()
    {
        Kind = SceneTriggerKind.UseItem, Id = spell.Spell!.Value, TimeMs = spell.TimeMs, HitsMainActor = true, IsOfVehicle = !IsSpellOfPlayer(spell),
        Description = $"{(IsSpellOfPlayer(spell) ? "the player" : $"{spell.Entry}, which the player controls,")} casts {spell.Spell} on the main actor"
    };

    /// <summary>The health is told with the next thing which the creature does.</summary>
    private const int HealthKnownMs = 2000;

    /// <returns>null = not known, or it does not fight</returns>
    private static float? HealthAfter(IReadOnlyList<SniffEvent> events, SniffEvent hit, string mainActor)
    {
        var fights = false;
        foreach (var e in events)
        {
            if (e.TimeMs > hit.TimeMs + HealthKnownMs)
                return null;
            if (e.Guid != mainActor)
                continue;
            if (e.TimeMs >= hit.TimeMs && e.HealthPct is { } health)
                return fights || e.InCombat == true ? health : null;
            fights = e.Type switch { SniffEventType.CombatEnter => true, SniffEventType.CombatExit or SniffEventType.Death or SniffEventType.Spawn => false, _ => fights };
        }
        return null;
    }

    private static uint? EntryOf(IReadOnlyList<SniffEvent> events, SniffEvent hit, string mainActor)
    {
        for (int i = events.FirstAt(hit.TimeMs); i < events.Count; ++i)
            if (events[i].Guid == mainActor)
                return events[i].Entry;
        return null;
    }

    /// <summary>What the player drives or steers does it.</summary>
    private static bool IsSpellOfVehicle(SniffEvent e, string mainActor) => IsSpellOfVehicle(e) && e.Guid != mainActor;

    private static bool IsSpellOfVehicle(SniffEvent e) =>
        e is { Type: SniffEventType.SpellCast, IsOfCreature: true, Spell: > 0, IsOfStranger: not true } && (e.ByPlayer == true || e.WhileControlled == true);

    /// <summary>The player of the sniff casts it on others, also with a vehicle.</summary>
    public static bool IsAimedByOwnPlayer(SniffEvent e) => IsSpellOfOwnPlayer(e) || IsSpellOfVehicle(e) && (e.Target is { } target && target != e.Guid || e.Targets?.Exists(t => t != e.Guid) == true);

    public static bool IsSpellOfPlayer(SniffEvent e) => e is { Type: SniffEventType.SpellCast, ObjectType: UniversalHighGuid.Player, Spell: > 0 };

    /// <summary>What happens to the player of the sniff has nothing to do with the spells of the others around.</summary>
    public static bool IsSpellOfOwnPlayer(SniffEvent e) => e.IsOfStranger != true && IsSpellOfPlayer(e);

    /// <summary>The main actor belongs to the player, or comes from a spell which a player cast right before.</summary>
    public static bool IsSummonOfPlayer(SniffObjectInfo actor, IReadOnlyList<SniffEvent> events, long spawnTime)
    {
        if (actor.SummonedByPlayer || actor.CreatedBySpell is not (> 0 and var spell))
            return actor.SummonedByPlayer;
        for (int i = events.FirstAt(spawnTime - MaxDelay); i < events.Count && events[i].TimeMs <= spawnTime; ++i)
            if (events[i].Spell == spell && (events[i].Type == SniffEventType.PlayerUseItem
                || events[i] is { Type: SniffEventType.SpellCast or SniffEventType.SpellCastStart, ObjectType: UniversalHighGuid.Player }))
                return true;
        return false;
    }

    /// <returns>null = nothing which starts scenes</returns>
    public static SceneTrigger? Of(SniffEvent e)
    {
        (SceneTriggerKind kind, uint id, string text)? found = e.Type switch
        {
            SniffEventType.QuestAccept => (SceneTriggerKind.QuestAccept, e.Quest ?? 0, $"quest {e.Quest} is accepted"),
            SniffEventType.QuestReward => (SceneTriggerKind.QuestReward, e.Quest ?? 0, $"quest {e.Quest} is rewarded"),
            SniffEventType.GossipSelect => (SceneTriggerKind.GossipSelect, e.Id ?? 0, $"the player selects gossip \"{e.Text}\" of menu {e.Id}"),
            SniffEventType.PlayerUseItem => (SceneTriggerKind.UseItem, e.Spell ?? 0, $"the player uses an item, spell {e.Spell}"),
            SniffEventType.PlayerUseGameobject => (SceneTriggerKind.UseGameObject, 0, $"the player uses gameobject {e.Entry}"),
            SniffEventType.PlayerSpellClick => (SceneTriggerKind.SpellClick, 0, $"the player clicks {e.Entry}"),
            SniffEventType.PlayerTextEmote when e is { IsOfCreature: true, Id: { } emote } && !TextEmotes.IsByClient(emote) => (SceneTriggerKind.TextEmote, emote, $"the player does the text emote {emote} at {e.Entry}"),
            SniffEventType.PlayerEnterAreatrigger => (SceneTriggerKind.AreaTrigger, e.Id ?? 0, $"the player enters areatrigger {e.Id}"),
            SniffEventType.Spawn => (SceneTriggerKind.Spawn, 0, DescribeSpawn(e.Entry)),
            _ => null
        };
        if (found is not { } f)
            return null;
        return new SceneTrigger
        {
            Kind = f.kind, Id = f.id, Option = e.OptionId ?? 0, OptionText = e.Type == SniffEventType.GossipSelect ? e.Text : null, Entry = e.Entry is > 0 ? e.Entry : null, Guid = e.Guid, ClosesGossip = e.ClosesWindow == true,
            IsGameObject = e.ObjectType == UniversalHighGuid.GameObject, TimeMs = e.TimeMs, Description = f.text
        };
    }
}
