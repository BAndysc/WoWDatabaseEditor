using System;
using System.Collections.Generic;
using System.ComponentModel;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Verification;

/// <summary>What starts a script.</summary>
/// <param name="Kind">of the event</param>
/// <param name="Id">the quest, the gossip menu, the spell or the area trigger, 0 = any</param>
/// <param name="Option">of the gossip menu</param>
/// <param name="Entry">what is used or clicked, null = the script does not tell it</param>
public sealed record ScriptedTrigger(SceneTriggerKind Kind, uint Id = 0, uint Option = 0, uint? Entry = null)
{
    /// <summary>A spawn of the database does not start it, only a summon does.</summary>
    public bool OnlySummons { get; init; }

    /// <summary>Only the giver of the quest, or the owner of the gossip menu, gets the event: it must be this creature. null = it does not matter.</summary>
    public uint? Giver { get; init; }

    /// <summary>It has at most so much health, in percent.</summary>
    public int HealthPct { get; init; }

    /// <summary>The packet tells the moment when the script begins.</summary>
    public bool StartsAtOnce => Kind is SceneTriggerKind.QuestAccept or SceneTriggerKind.QuestReward or SceneTriggerKind.GossipSelect or SceneTriggerKind.SpellClick or SceneTriggerKind.UseGameObject
        or SceneTriggerKind.TextEmote or SceneTriggerKind.Spawn or SceneTriggerKind.Death or SceneTriggerKind.SpellEvent or SceneTriggerKind.Boarding;

    /// <summary>It happens to the creature which has the script: when it happens to several of them, each runs it.</summary>
    public bool StartsEachOnItsOwn => Kind is SceneTriggerKind.Spawn or SceneTriggerKind.UseItem or SceneTriggerKind.SpellClick or SceneTriggerKind.Boarding or SceneTriggerKind.Aggro or SceneTriggerKind.LowHealth
        or SceneTriggerKind.Death;

    /// <summary>The same creature does not start it again before.</summary>
    public long RestMs { get; init; }

    /// <summary>It is only once until the creature leaves the fight or dies.</summary>
    private const long Once = long.MaxValue;
    public bool IsOnce => RestMs == Once;

    /// <returns>null = nothing which a sniff shows, e.g. a signal of another script or a timer</returns>
    public static ScriptedTrigger? Of(SmartEvent e, SmartSceneReference script) => (script.ScriptType, e.Id) switch
    {
        (SmartScriptType.AreaTrigger, _) => new ScriptedTrigger(SceneTriggerKind.AreaTrigger, (uint)script.EntryOrGuid),
        (SmartScriptType.GameObject, SmartEventType.GossipHello) => new ScriptedTrigger(SceneTriggerKind.UseGameObject, Entry: script.EntryOrGuid > 0 ? (uint)script.EntryOrGuid : null),
        (_, SmartEventType.AcceptedQuest) => new ScriptedTrigger(SceneTriggerKind.QuestAccept, (uint)e.Params[0]) { RestMs = (long)Math.Max(e.Params[1], e.Params[2]), Giver = GiverOf(script) },
        (_, SmartEventType.RewardQuest) => new ScriptedTrigger(SceneTriggerKind.QuestReward, (uint)e.Params[0]) { RestMs = (long)Math.Max(e.Params[1], e.Params[2]), Giver = GiverOf(script) },
        (_, SmartEventType.GossipSelect) => new ScriptedTrigger(SceneTriggerKind.GossipSelect, (uint)e.Params[0], (uint)e.Params[1]) { Giver = GiverOf(script) },
        (SmartScriptType.Creature, SmartEventType.GossipHello) => new ScriptedTrigger(SceneTriggerKind.GossipHello),
        (SmartScriptType.Creature, SmartEventType.SpellHit) => new ScriptedTrigger(SceneTriggerKind.UseItem, (uint)e.Params[0])
        {
            RestMs = e.Flags?.HasFlag(SmartEventFlags.NotRepeatable) == true ? Once : (long)Math.Max(e.Params[2], e.Params[3])
        },
        (SmartScriptType.Creature, SmartEventType.SpellClick) => new ScriptedTrigger(SceneTriggerKind.SpellClick, Entry: script.EntryOrGuid > 0 ? (uint)script.EntryOrGuid : null),
        (SmartScriptType.Creature, SmartEventType.ReceiveEmote) => new ScriptedTrigger(SceneTriggerKind.TextEmote, (uint)e.Params[0]) { RestMs = (long)Math.Max(e.Params[1], e.Params[2]), Giver = GiverOf(script) },
        (SmartScriptType.Creature, SmartEventType.JustSummoned or SmartEventType.Respawn or SmartEventType.JustCreated or SmartEventType.AiInit or SmartEventType.Reset) => new ScriptedTrigger(SceneTriggerKind.Spawn) { OnlySummons = e.Id == SmartEventType.JustSummoned },
        (SmartScriptType.Creature, SmartEventType.PassengerBoarded) => new ScriptedTrigger(SceneTriggerKind.Boarding),
        (SmartScriptType.Creature, SmartEventType.Aggro) => new ScriptedTrigger(SceneTriggerKind.Aggro),
        (SmartScriptType.Creature, SmartEventType.Death) => new ScriptedTrigger(SceneTriggerKind.Death),
        (SmartScriptType.Creature, SmartEventType.Health) => new ScriptedTrigger(SceneTriggerKind.LowHealth)
        {
            HealthPct = (int)e.Params[1], RestMs = e.Flags?.HasFlag(SmartEventFlags.NotRepeatable) == true ? Once : (long)Math.Max(e.Params[2], e.Params[3])
        },
        _ => null
    };

    private static uint? GiverOf(SmartSceneReference script) => script is { ScriptType: SmartScriptType.Creature, EntryOrGuid: > 0 and var entry } ? (uint)entry : null;

    /// <returns>null = nothing which a sniff shows, e.g. a timer</returns>
    public static ScriptedTrigger? Of(EventAiEvent e) => e.Id switch
    {
        EventAiEventType.Spawned => new ScriptedTrigger(SceneTriggerKind.Spawn),
        EventAiEventType.Aggro => new ScriptedTrigger(SceneTriggerKind.Aggro),
        EventAiEventType.Death => new ScriptedTrigger(SceneTriggerKind.Death),
        EventAiEventType.Health => new ScriptedTrigger(SceneTriggerKind.LowHealth)
        {
            HealthPct = (int)e.Params[0], RestMs = e.Flags?.HasFlag(EventAiEventFlags.Repeatable) == true ? (long)Math.Max(e.Params[2], e.Params[3]) : Once
        },
        EventAiEventType.ReceiveEmote => new ScriptedTrigger(SceneTriggerKind.TextEmote, (uint)e.Params[0]),
        EventAiEventType.SpellHit => new ScriptedTrigger(SceneTriggerKind.UseItem, (uint)e.Params[0])
        {
            RestMs = e.Flags?.HasFlag(EventAiEventFlags.Repeatable) == true ? (long)Math.Max(e.Params[2], e.Params[3]) : Once
        },
        _ => null
    };

    public static ScriptedTrigger? Of(DbScriptReference script) => script.Type switch
    {
        DbScriptTable.QuestStart => new ScriptedTrigger(SceneTriggerKind.QuestAccept, (uint)script.Id),
        DbScriptTable.QuestEnd => new ScriptedTrigger(SceneTriggerKind.QuestReward, (uint)script.Id),
        DbScriptTable.GoTemplateUse => new ScriptedTrigger(SceneTriggerKind.UseGameObject, Entry: (uint)script.Id),
        _ => null
    };

    public override string ToString() => Kind switch
    {
        SceneTriggerKind.QuestAccept => $"quest {Id} is accepted",
        SceneTriggerKind.QuestReward => $"quest {Id} is rewarded",
        SceneTriggerKind.GossipSelect => $"option {Option} of gossip menu {Id} is selected",
        SceneTriggerKind.UseItem => $"spell {Id} hits it",
        SceneTriggerKind.UseGameObject => $"gameobject {Entry} is used",
        SceneTriggerKind.SpellEvent => $"the player casts {Id}, which sends the event",
        SceneTriggerKind.SpellClick => $"{Entry} is clicked",
        SceneTriggerKind.TextEmote => $"the player does the text emote {Id} at it",
        SceneTriggerKind.AreaTrigger => $"the player enters areatrigger {Id}",
        SceneTriggerKind.Boarding => "somebody gets on it",
        SceneTriggerKind.Aggro => "it begins to fight",
        SceneTriggerKind.Death => "it dies",
        SceneTriggerKind.LowHealth => $"it has at most {HealthPct}% health",
        SceneTriggerKind.GossipHello => "the player begins to talk to it",
        _ => "it spawns"
    };
}

/// <summary>Whether the thing which starts the script happened in the sniff, when the script had to start.</summary>
public sealed record TriggerCheck
{
    [Description("What starts the script")]
    public required string Script { get; init; }
    public required VerificationResult Result { get; init; }
    [Description("What happened in the sniff around the start: a scene has its own reason, so this is only a hint")]
    public string? Sniff { get; init; }
    [Description("What is wrong with the start, no matter what happened in the sniff")]
    public string? Why { get; init; }
    public int? Packet { get; init; }

    /// <summary>The times of the start are not exact: the script can have pauses which the sniff has not.</summary>
    private const int NearMs = 5000;
    /// <summary>Later than this it is no matter of the network.</summary>
    private const int LateMs = 1500;
    /// <summary>The client is told some things later than they happen, e.g. a spawn after its first line.</summary>
    private const int ToldLaterMs = 500;
    /// <summary>In percent: what is seen is rounded, and told later.</summary>
    private const int HealthTolerance = 1;

    /// <param name="trigger">of the script</param>
    /// <param name="events">of the sniff, in the order of time</param>
    /// <param name="mainActor">who has the script</param>
    /// <param name="startMs">when the script had to start</param>
    /// <param name="slackMs">how exact this time is</param>
    public static TriggerCheck Of(ScriptedTrigger trigger, IReadOnlyList<SniffEvent> events, string mainActor, long startMs, int slackMs = 0)
    {
        var (same, sameKind, other) = Search(trigger, events, mainActor, startMs);
        if (same is { Entry: > 0 and var giver } && trigger.Giver is { } needed && giver != needed)
            return new TriggerCheck
            {
                Script = trigger.ToString(), Result = VerificationResult.Differs, Packet = same.Packet,
                Why = $"The {(trigger.Kind switch { SceneTriggerKind.GossipSelect => "option is one of", SceneTriggerKind.TextEmote => "emote is at", _ => "quest is one of" })} {giver}, only that one gets the event: the script has to be there, not at {needed}"
            };
        // the server starts the script at once
        if (same != null && trigger.StartsAtOnce && startMs - same.TimeMs is var delay && delay > LateMs + slackMs)
            return new TriggerCheck
            {
                Script = trigger.ToString(), Result = VerificationResult.Differs, Packet = same.Packet,
                Why = $"It happened {delay.Seconds()} before the script had to start: the first pause of the script is too short by that"
            };
        if (same != null && trigger.StartsAtOnce && same.TimeMs - startMs is var early && early > LateMs + slackMs)
            return new TriggerCheck
            {
                Script = trigger.ToString(), Result = VerificationResult.Differs, Packet = same.Packet,
                Why = $"The script had to start {early.Seconds()} before it happened: the first pause of the script is too long by that"
            };
        // a sniff has all area triggers which the player entered
        if (same == null && trigger.Kind == SceneTriggerKind.AreaTrigger && FindAreaTrigger(events, trigger.Id) is { } elsewhere)
            return new TriggerCheck
            {
                Script = trigger.ToString(), Result = VerificationResult.Differs, Packet = elsewhere.Packet,
                Why = "The player entered it at other times only" + ((sameKind ?? other) is { } instead ? $". Around the start: {SceneTrigger.Of(instead)?.Description}" : "")
            };
        var found = same ?? sameKind ?? other;
        return new TriggerCheck
        {
            Script = trigger.ToString(), Why = found == null ? $"Nothing happened in the {NearMs / 1000} s before and after the start of the script" : null,
            Packet = found?.Packet, Sniff = same != null || found == null ? null : SceneTrigger.Of(found)?.Description,
            // it was there before, or the player did something else: a sniff has all what the player does
            Result = same != null ? VerificationResult.Confirmed
                : sameKind != null || trigger.Kind is not (SceneTriggerKind.UseItem or SceneTriggerKind.AreaTrigger or SceneTriggerKind.LowHealth or SceneTriggerKind.SpellEvent)
                ? VerificationResult.Differs : VerificationResult.CantTell
        };
    }

    /// <summary>What a script does can't come before its start: then something else started it, even when its own start happened soon after.</summary>
    /// <param name="trigger">of the script</param>
    /// <param name="events">of the sniff</param>
    /// <param name="mainActor">who has the script</param>
    /// <param name="actors">of the scene</param>
    /// <param name="sceneMs">the first step of the scene</param>
    /// <param name="startMs">when the start of the script happened</param>
    /// <param name="lastStepMs">the last step of the script which was seen, null = none</param>
    public TriggerCheck WhenAllComesBefore(ScriptedTrigger trigger, IReadOnlyList<SniffEvent> events, string mainActor, IReadOnlySet<string> actors, long sceneMs, long startMs, long? lastStepMs)
    {
        if (Result != VerificationResult.Confirmed || !trigger.StartsAtOnce || startMs - lastStepMs is not (> ToldLaterMs and var early))
            return this;
        var real = SceneTrigger.Find(events, mainActor, actors, sceneMs)?.Description;
        return this with
        {
            Result = VerificationResult.Differs, Sniff = real,
            Why = $"All what the script does was seen before that, the last step {early.Seconds()} before: something else starts it{(real == null ? "" : $". Right before the scene: {real}")}"
        };
    }

    /// <returns>the first time in the sniff, null = never</returns>
    private static SniffEvent? FindAreaTrigger(IReadOnlyList<SniffEvent> events, uint areaTrigger)
    {
        foreach (var e in events)
            if (e.Type == SniffEventType.PlayerEnterAreatrigger && e.Id == areaTrigger)
                return e;
        return null;
    }

    /// <summary>When it happened, null = it didn't around this time.</summary>
    /// <param name="trigger">of the script</param>
    /// <param name="events">of the sniff, in the order of time</param>
    /// <param name="mainActor">who has the script</param>
    /// <param name="aroundMs">the start of the scene</param>
    public static long? TimeOf(ScriptedTrigger trigger, IReadOnlyList<SniffEvent> events, string mainActor, long aroundMs) => Search(trigger, events, mainActor, aroundMs).Same?.TimeMs;

    /// <param name="Same">the trigger itself</param>
    /// <param name="SameKind">e.g. another quest</param>
    /// <param name="Other">something else which can start a script</param>
    private readonly record struct Found(SniffEvent? Same, SniffEvent? SameKind, SniffEvent? Other);

    private static Found Search(ScriptedTrigger trigger, IReadOnlyList<SniffEvent> events, string mainActor, long startMs)
    {
        SniffEvent? hit = null, same = null, sameKind = null, other = null;
        for (int i = events.FirstAt(startMs - NearMs); i < events.Count && events[i].TimeMs <= startMs + NearMs; ++i)
        {
            var e = events[i];
            if (IsHit(trigger, e, mainActor))
                hit = Closer(hit, e, startMs);
            else if (SceneTrigger.Of(e) is { } seen && (seen.Kind != SceneTriggerKind.Spawn || e.Guid == mainActor))
            {
                if (IsSame(trigger, seen) && !(IsClickOnAnother(trigger, e, mainActor) && !IsSpawnedAfter(events, i, mainActor)))
                    same = Closer(same, e, startMs);
                else if (trigger.Kind == seen.Kind)
                    sameKind = Closer(sameKind, e, startMs);
                else
                    other = Closer(other, e, startMs);
            }
        }
        // (the player can have used the item on somebody else)
        same = hit ?? same;
        // the player read the menu and then chose something
        if (trigger.Kind == SceneTriggerKind.GossipHello && other is { Type: SniffEventType.GossipSelect } chosen && same?.TimeMs < chosen.TimeMs
            && chosen.TimeMs <= startMs + SceneBuilder.SameMomentMs)
            same = null;
        return new Found(same, sameKind, other);
    }

    /// <summary>Players click one creature of the entry after another, each starts its own script.</summary>
    private static bool IsClickOnAnother(ScriptedTrigger trigger, SniffEvent e, string mainActor) => trigger.Kind == SceneTriggerKind.SpellClick && e.Guid != null && e.Guid != mainActor;

    /// <summary>Then nobody could click it: the click on another one brought it.</summary>
    private static bool IsSpawnedAfter(IReadOnlyList<SniffEvent> events, int click, string mainActor)
    {
        for (int i = click + 1; i < events.Count && events[i].TimeMs <= events[click].TimeMs + NearMs; ++i)
            if (events[i].Type == SniffEventType.Spawn && events[i].Guid == mainActor)
                return true;
        return false;
    }

    private static SniffEvent Closer(SniffEvent? one, SniffEvent other, long time) => one == null || Math.Abs(other.TimeMs - time) < Math.Abs(one.TimeMs - time) ? other : one;

    /// <summary>It happens to the main actor, and is no trigger of a draft.</summary>
    internal static bool IsHit(ScriptedTrigger trigger, SniffEvent e, string mainActor) => trigger.Kind switch
    {
        SceneTriggerKind.UseItem => e.Type == SniffEventType.SpellCast && (trigger.Id == 0 || e.Spell == trigger.Id) && e.IsOn(mainActor),
        SceneTriggerKind.SpellEvent => SceneTrigger.IsSpellOfPlayer(e) && e.Spell == trigger.Id,
        SceneTriggerKind.Aggro => e.Type is SniffEventType.CombatEnter or SniffEventType.AiReaction && e.Guid == mainActor,
        SceneTriggerKind.Death => e.Type == SniffEventType.Death && e.Guid == mainActor,
        SceneTriggerKind.Boarding => e.Type == SniffEventType.VehicleEnter && e.Target == mainActor,
        SceneTriggerKind.GossipHello => e.Type == SniffEventType.GossipHello && e.Guid == mainActor,
        SceneTriggerKind.LowHealth => e.HealthPct <= trigger.HealthPct + HealthTolerance && e.Guid == mainActor && e.Type is not (SniffEventType.CombatExit or SniffEventType.Death),
        _ => false
    };

    internal static bool IsSame(ScriptedTrigger trigger, SceneTrigger seen) => trigger.Kind == seen.Kind && (trigger.Id == 0 || trigger.Id == seen.Id) && trigger.Kind switch
    {
        SceneTriggerKind.GossipSelect => trigger.Option == seen.Option,
        SceneTriggerKind.UseGameObject or SceneTriggerKind.SpellClick => trigger.Entry == null || seen.Entry == null || trigger.Entry == seen.Entry,
        _ => true
    };
}
