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
    AreaTrigger,
    /// <summary>Only of scripts: a fight begins with it, but what comes then is no scene for a draft.</summary>
    Aggro,
    /// <summary>Only of scripts.</summary>
    Death,
    /// <summary>Only of scripts: the player begins to talk to it.</summary>
    GossipHello
}

/// <summary>What happened right before a scene, so what probably starts it.</summary>
public sealed record SceneTrigger
{
    /// <summary>The scene starts that long after it.</summary>
    public const int MaxDelay = 5000;

    /// <summary>A script answers to the spell of a player at once.</summary>
    private const int MaxAnswerMs = 500;

    public required SceneTriggerKind Kind { get; init; }
    /// <summary>The quest, the gossip menu, the spell of the item or the area trigger.</summary>
    public required uint Id { get; init; }
    public uint Option { get; init; }
    /// <summary>The quest giver, the creature of the gossip, what was clicked or spawned. Null = unknown.</summary>
    public uint? Entry { get; init; }
    public bool IsGameObject { get; init; }
    public required long TimeMs { get; init; }
    public required string Description { get; init; }
    /// <summary>From it to the first step of the scene. Negative = something else happened before it.</summary>
    public long DelayMs { get; init; }
    /// <summary>The spell of the item was cast on the main actor.</summary>
    public bool HitsMainActor { get; init; }
    /// <summary>The main actor is a summon of the player.</summary>
    public bool SummonedByPlayer { get; init; }

    /// <summary>An event of the creature starts the scene, and the player made it happen.</summary>
    public bool IsPlayerTheSource(uint mainEntry) => Kind == SceneTriggerKind.Spawn && Entry == mainEntry && SummonedByPlayer || Kind == SceneTriggerKind.UseItem && HitsMainActor;

    /// <summary>It is clear that it has to do with the creatures. Otherwise it can be a coincidence: the player does something all the time.</summary>
    public async Task<bool> IsAbout(IReadOnlyCollection<uint> entries, IDatabaseProvider database)
    {
        if (Kind == SceneTriggerKind.Spawn || HitsMainActor || !IsGameObject && Entry is { } entry && entries.Contains(entry))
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

    /// <summary>The last thing the player did before the start, or the spawn of the main actor. The events are in the order of time.</summary>
    public static SceneTrigger? Find(IReadOnlyList<SniffEvent> events, string mainActor, IReadOnlySet<string> actors, long start)
    {
        SceneTrigger? spawn = null, otherSpawn = null, action = null, beforeObject = null;
        string? usedObject = null;
        for (int i = LowerBound(events, start - MaxDelay); i < events.Count && events[i].TimeMs <= start; ++i)
        {
            var e = events[i];
            if (Of(e) is not { } found)
            {
                // it was only opened for what is in it
                if (e.Type == SniffEventType.Loot && usedObject != null && e.Guid == usedObject && action?.Kind == SceneTriggerKind.UseGameObject)
                    (action, usedObject) = (beforeObject, null);
                if (action is { Kind: SceneTriggerKind.UseItem } item && e.Spell == item.Id && e.Type is SniffEventType.SpellCast && (e.Target == mainActor || e.Targets?.Contains(mainActor) == true))
                    action = item with { HitsMainActor = true, TimeMs = e.TimeMs }; // the event of the script comes with the hit
            }
            else if (found.Kind != SceneTriggerKind.Spawn)
            {
                if (found.Kind == SceneTriggerKind.UseGameObject)
                    (beforeObject, usedObject) = (action, e.Guid);
                // both at once: the one which starts the scene does it every time
                if (!(found.Kind == SceneTriggerKind.UseGameObject && action is { Kind: SceneTriggerKind.AreaTrigger } area && StartsItAgain(events, area, mainActor, start)))
                    action = found;
            }
            else if (e.Guid == mainActor)
                spawn = found;
            else if (e.Guid != null && actors.Contains(e.Guid))
                otherSpawn = found;
        }
        if (spawn != null && action != null)
            return spawn with { Description = $"{spawn.Description} ({action.Description})" };
        return spawn ?? action ?? otherSpawn ?? FindSpell(events, mainActor, start);
    }

    /// <summary>The first line of the scene is said once more, and the player entered the area trigger before that, too.</summary>
    private static bool StartsItAgain(IReadOnlyList<SniffEvent> events, SceneTrigger area, string mainActor, long start)
    {
        string? line = null;
        for (int i = LowerBound(events, start); i < events.Count && events[i].TimeMs <= start + SceneBuilder.SameMomentMs && line == null; ++i)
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
        for (int i = LowerBound(events, line - MaxDelay); i < events.Count && events[i].TimeMs <= line; ++i)
        {
            var e = events[i];
            if (IsSpellOfPlayer(e) && e.Target == mainActor)
                (spell, step) = (e, null);
            else if (e.Guid == mainActor && SceneBuilder.IsStep(e))
                step ??= e;
        }
        return spell == null || (step?.TimeMs ?? line) - spell.TimeMs > MaxAnswerMs ? null : new SceneTrigger
        {
            Kind = SceneTriggerKind.UseItem, Id = spell.Spell!.Value, TimeMs = spell.TimeMs, HitsMainActor = true, Description = $"the player casts {spell.Spell} on the main actor"
        };
    }

    public static bool IsSpellOfPlayer(SniffEvent e) => e is { Type: SniffEventType.SpellCast, ObjectType: UniversalHighGuid.Player, Spell: > 0 };

    /// <summary>The main actor belongs to the player, or comes from a spell which a player cast right before.</summary>
    public static bool IsSummonOfPlayer(SniffObjectInfo actor, IReadOnlyList<SniffEvent> events, long spawnTime)
    {
        if (actor.SummonedByPlayer || actor.CreatedBySpell is not (> 0 and var spell))
            return actor.SummonedByPlayer;
        for (int i = LowerBound(events, spawnTime - MaxDelay); i < events.Count && events[i].TimeMs <= spawnTime; ++i)
            if (events[i].Spell == spell && (events[i].Type == SniffEventType.PlayerUseItem || events[i] is { Type: SniffEventType.SpellCast or SniffEventType.SpellCastStart, ObjectType: UniversalHighGuid.Player }))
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
            SniffEventType.PlayerEnterAreatrigger => (SceneTriggerKind.AreaTrigger, e.Id ?? 0, $"the player enters areatrigger {e.Id}"),
            SniffEventType.Spawn => (SceneTriggerKind.Spawn, 0, $"{e.Entry} is spawned"),
            _ => null
        };
        if (found is not { } f)
            return null;
        return new SceneTrigger
        {
            Kind = f.kind, Id = f.id, Option = e.OptionId ?? 0, Entry = e.Entry is > 0 ? e.Entry : null, IsGameObject = e.ObjectType == UniversalHighGuid.GameObject, TimeMs = e.TimeMs, Description = f.text
        };
    }

    public static int LowerBound(IReadOnlyList<SniffEvent> events, long time)
    {
        int low = 0, high = events.Count;
        while (low < high)
        {
            var middle = (low + high) / 2;
            if (events[middle].TimeMs < time)
                low = middle + 1;
            else
                high = middle;
        }
        return low;
    }
}
