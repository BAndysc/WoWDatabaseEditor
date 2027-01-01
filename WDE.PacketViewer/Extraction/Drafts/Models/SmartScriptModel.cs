using System;
using System.Linq;
using System.Collections.Generic;
using System.Text.Json;
using System.Text.Json.Serialization;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Drafts.Models;

[JsonConverter(typeof(JsonNumberEnumConverter<SmartEventType>))]
public enum SmartEventType
{
    UpdateInCombat = 0,
    UpdateOutOfCombat = 1,
    Health = 2,
    Aggro = 4,
    Death = 6,
    /// <summary>It leaves a fight and goes home.</summary>
    Evade = 7,
    SpellHit = 8,
    Range = 9,
    /// <summary>Every time it spawns, the first one too.</summary>
    Respawn = 11,
    /// <summary>A friend has lost so much health, not in percent. Not all cores have it any more.</summary>
    FriendlyHealthDeficit = 14,
    FriendlyMissingBuff = 16,
    /// <summary>After a fight, or when a script let it evade.</summary>
    ReachedHome = 21,
    /// <summary>These four are only for the scripts of quests.</summary>
    QuestAccepted = 47,
    QuestObjectiveCompleted = 48,
    QuestCompleted = 49,
    QuestRewarded = 50,
    /// <summary>The time of a line is over.</summary>
    TextOver = 52,
    /// <summary>A movement is over: its type and the id of the point.</summary>
    MovementInform = 34,
    TimedEventTriggered = 59,
    /// <summary>A timer in and out of combat.</summary>
    Update = 60,
    AcceptedQuest = 19,
    RewardQuest = 20,
    /// <summary>The number is a row of EmotesText.</summary>
    ReceiveEmote = 22,
    PassengerBoarded = 27,
    DataSet = 38,
    WaypointReached = 40,
    AreaTrigger = 46,
    /// <summary>Every time it spawns or comes home from a fight.</summary>
    Reset = 25,
    /// <summary>When its AI is made, before the first spawn.</summary>
    AiInit = 37,
    JustSummoned = 54,
    /// <summary>Only the first spawn, or a summon.</summary>
    JustCreated = 63,
    WaypointEnded = 58,
    GossipSelect = 62,
    GossipHello = 64,
    /// <summary>Not in Cataclysm.</summary>
    SummonedUnitDies = 82,
    SpellClick = 73,
    FriendlyHealth = 74,
    /// <summary>Only AzerothCore: of a path which <see cref="SmartActionType.MovementPathStart"/> started.</summary>
    MovementPathReached = 108,
    MovementPathEnded = 109,
    /// <summary>Only TrinityCore master, in the script of the event itself.</summary>
    EventSent = 87
}

[JsonConverter(typeof(JsonNumberEnumConverter<SmartActionType>))]
public enum SmartActionType
{
    Talk = 1,
    SetFaction = 2,
    Sound = 4,
    Emote = 5,
    RandomEmote = 10,
    Cast = 11,
    Summon = 12,
    /// <summary>The quest of the one who gets it is complete.</summary>
    CallEventHappens = 15,
    SetEmoteState = 17,
    /// <summary>Not in all cores, see <see cref="ISmartScriptDialect.ChangeUnitFlags"/>.</summary>
    SetUnitFlags = 18,
    RemoveUnitFlags = 19,
    /// <summary>With 0 it no longer attacks.</summary>
    AutoAttack = 20,
    SetPhase = 22,
    ChangePhase = 23,
    Evade = 24,
    FleeForAssist = 25,
    CallGroupEventHappens = 26,
    CombatStop = 27,
    RemoveAura = 28,
    RandomPhase = 30,
    RandomPhaseOfRange = 31,
    CallKilledMonster = 33,
    Follow = 29,
    UpdateTemplate = 36,
    Die = 37,
    Despawn = 41,
    SetInvincibilityHealth = 42,
    SetData = 45,
    SetActive = 48,
    AttackStart = 49,
    SummonObject = 50,
    WaypointStart = 53,
    WaypointPause = 54,
    SetRun = 59,
    /// <summary>The kind of the movement, and its speed.</summary>
    SetMovementSpeed = 136,
    Teleport = 62,
    StoreTarget = 64,
    SetOrientation = 66,
    CreateTimedEvent = 67,
    RemoveTimedEvent = 74,
    /// <summary>Only AzerothCore, another action on the others: see <see cref="ISmartScriptDialect.Go"/>.</summary>
    MoveForward = 46,
    MoveToPosition = 69,
    /// <summary>Not on AzerothCore.</summary>
    MoveOffset = 114,
    /// <summary>Only on AzerothCore.</summary>
    RiseUp = 114,
    /// <summary>An object which waits for a script appears, some cores respawn creatures with it, too.</summary>
    RespawnObject = 70,
    /// <summary>A set of the creature, or when it is 0 the items.</summary>
    Equip = 71,
    CloseGossip = 72,
    TriggerTimedEvent = 73,
    CallTimedActionList = 80,
    SetNpcFlags = 81,
    AddNpcFlags = 82,
    RemoveNpcFlags = 83,
    SimpleTalk = 84,
    SelfCast = 85,
    CrossCast = 86,
    CallRandomTimedActionList = 87,
    CallRandomRangeTimedActionList = 88,
    SetUnitBytes1 = 90,
    RemoveUnitBytes1 = 91,
    Jump = 97,
    /// <summary>It can't walk until the same action sets it free.</summary>
    SetRoot = 103,
    /// <summary>Not on AzerothCore.</summary>
    PauseMovement = 127,
    /// <summary>Only from Cataclysm on.</summary>
    PlayAnimKit = 128,
    TriggerRandomTimedEvent = 125,
    InvokerCast = 134,
    SetImmuneToPlayers = 144,
    SetImmuneToCreatures = 145,
    SetUninteractible = 146,
    /// <summary>Only TrinityCore master, see <see cref="ISmartScriptDialect.CompleteQuest"/>.</summary>
    CompleteQuest = 152,
    /// <summary>Only AzerothCore: the path is one which creatures walk without a script, too.</summary>
    MovementPathStart = 232,
    /// <summary>Only AzerothCore.</summary>
    PauseOfPath = 235,
    /// <summary>Only in the editor: the actions after it come when the path or the move before it is over.</summary>
    AfterMovement = 9995,
    /// <summary>Only in the editor: a pause in an inline list.</summary>
    After = 9996,
    /// <summary>Only in the editor: the actions after it are a timed action list.</summary>
    BeginInlineActionList = 9997,
    /// <summary>Only in the editor: a pause between the actions of an event, without a list.</summary>
    Wait = 9999
}

[JsonConverter(typeof(JsonNumberEnumConverter<SmartTargetType>))]
public enum SmartTargetType
{
    None = 0,
    Self = 1,
    Victim = 2,
    Random = 5,
    RandomNotTop = 6,
    Invoker = 7,
    Position = 8,
    CreatureRange = 9,
    CreatureGuid = 10,
    CreatureDistance = 11,
    /// <summary>What <see cref="SmartActionType.StoreTarget"/> found.</summary>
    Stored = 12,
    GameObjectRange = 13,
    GameObjectGuid = 14,
    GameObjectDistance = 15,
    ClosestCreature = 19,
    ClosestGameObject = 20,
    ClosestPlayer = 21,
    ClosestFriend = 26,
    OwnerOrSummoner = 23,
    /// <summary>All with whom it fights.</summary>
    ThreatList = 24
}

[Flags]
[JsonConverter(typeof(JsonNumberEnumConverter<SmartEventFlags>))]
public enum SmartEventFlags
{
    None = 0,
    NotRepeatable = 0x1,
    /// <summary>In dungeons, one flag for each difficulty. Some cores do not use them any more.</summary>
    Difficulties = 0x1E,
    /// <summary>Only in debug builds of the server.</summary>
    DebugOnly = 0x80,
    /// <summary>Without it the server skips the event while somebody controls the creature, e.g. steers it as a vehicle.</summary>
    WhileCharmed = 0x200
}

[Flags]
public enum SmartCastFlags
{
    None = 0,
    Triggered = 0x2,
    AuraNotPresent = 0x20,
    /// <summary>The caster comes closer only when it can't cast.</summary>
    CombatMove = 0x40
}

/// <summary>When the actions of an inline list run.</summary>
public enum SmartActionListTimer
{
    OutOfCombat = 0,
    InCombat = 1,
    Always = 2
}

/// <summary>How AzerothCore moves a creature on its path.</summary>
public enum AzerothForcedMovement
{
    /// <summary>As it moves already.</summary>
    None = 0,
    Walk = 1,
    Run = 2
}

/// <summary>How long an animation kit is played.</summary>
public enum SmartAnimKitType
{
    OneShot = 0,
    /// <summary>Until another one is set.</summary>
    Ai = 1
}

/// <summary>Where AzerothCore finds the path of <see cref="SmartActionType.MovementPathStart"/>.</summary>
public enum SmartPathSource
{
    Movement = 0,
    SmartAi = 1
}

public enum SmartSummonType
{
    TimedOrDeadDespawn = 1,
    TimedOrCorpseDespawn = 2,
    TimedDespawn = 3
}

public sealed record SmartTarget(SmartTargetType Id, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ScriptParameters Params = default)
{
    /// <summary>For the reader: the tools take the id.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name => ScriptNames.Of(Id);
    public double? X { get; init; }
    public double? Y { get; init; }
    public double? Z { get; init; }
    public double? O { get; init; }

    public static SmartTarget At(float x, float y, float z, float o) => new(SmartTargetType.Position) { X = x, Y = y, Z = z, O = o };
}

public static class SmartActionExtensions
{
    /// <summary>A longer range of lists is a mistake.</summary>
    private const int MaxLists = 50;

    /// <summary>All timed action lists which the action can start.</summary>
    public static IEnumerable<long> StartedLists(this SmartAction action) => action.Id switch
    {
        SmartActionType.CallTimedActionList => [action.Params[0]],
        SmartActionType.CallRandomTimedActionList or SmartActionType.CallRandomRangeTimedActionList => action.RandomLists(),
        _ => []
    };

    /// <summary>The timed action lists one of which the action starts.</summary>
    public static IEnumerable<long> RandomLists(this SmartAction action)
    {
        if (action.Id == SmartActionType.CallRandomTimedActionList)
            return action.Params.Where(list => list != 0).Distinct();
        return RangeOf(action, MaxLists);
    }

    /// <summary>More phases don't exist.</summary>
    private const int MaxPhases = 12;

    /// <summary>The phases one of which begins with the action.</summary>
    public static IEnumerable<long> RandomPhases(this SmartAction action) =>
        action.Id == SmartActionType.RandomPhase ? action.Params.Where(phase => phase != 0).Distinct() : RangeOf(action, MaxPhases);

    private static IEnumerable<long> RangeOf(SmartAction action, int longest)
    {
        var (first, last) = (action.Params[0], action.Params[1]);
        return first <= 0 || last < first ? [] : Enumerable.Range(0, (int)Math.Min(last - first + 1, longest)).Select(i => first + i);
    }
}

public static class SmartTargetExtensions
{
    /// <returns>the entry of the creature, 0 = it is no creature, or not known</returns>
    public static uint CreatureOf(this SmartTarget? target, uint self) => target?.Id switch
    {
        null or SmartTargetType.None or SmartTargetType.Self or SmartTargetType.Position => self,
        SmartTargetType.CreatureGuid => (uint)target.Params[1],
        SmartTargetType.ClosestCreature or SmartTargetType.CreatureRange or SmartTargetType.CreatureDistance => (uint)target.Params[0],
        _ => 0
    };

    /// <returns>the entry of the gameobject, null = it is none</returns>
    public static uint? GameObjectOf(this SmartTarget? target) => target?.Id switch
    {
        SmartTargetType.GameObjectGuid => (uint)target.Params[1],
        SmartTargetType.GameObjectRange or SmartTargetType.GameObjectDistance or SmartTargetType.ClosestGameObject => (uint)target.Params[0],
        _ => null
    };

    /// <returns>the guid in the database, when it is one spawn</returns>
    public static uint? SpawnOf(this SmartTarget? target) => target is { Id: SmartTargetType.CreatureGuid } ? (uint)target.Params[0] : null;

    /// <returns>Entry 0 = no creature, or not known which one</returns>
    public static SmartActor ActorOf(this SmartTarget? target, SmartActor self)
    {
        if (target is null or { Id: SmartTargetType.None or SmartTargetType.Self or SmartTargetType.Position })
            return self;
        var entry = target.CreatureOf(self.Entry);
        // the closest one is never the creature itself
        return new SmartActor(entry, target.SpawnOf(), target.Id == SmartTargetType.ClosestCreature && entry == self.Entry && !self.IsAnother);
    }

    public static bool IsAllCreatures(this SmartTarget? target) => target is { Id: SmartTargetType.CreatureRange or SmartTargetType.CreatureDistance };

    /// <summary>With a player there the creature itself speaks, to the player.</summary>
    public static uint SpeakerOf(this SmartTarget? target, uint self) => target.SpeakerOf(new SmartActor(self)).Entry;
    public static SmartActor SpeakerOf(this SmartTarget? target, SmartActor self) => target.ActorOf(self) is { Entry: not 0 } creature ? creature : self;
}

/// <summary>A creature which a script tells what to do.</summary>
/// <param name="Entry">0 = no creature, or not known which one</param>
/// <param name="Spawn">when the script names it</param>
/// <param name="IsAnother">not the one with the script, but another one of its entry</param>
public readonly record struct SmartActor(uint Entry, uint? Spawn = null, bool IsAnother = false);

public sealed record SmartAction(SmartActionType Id, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ScriptParameters Params = default)
{
    /// <summary>For the reader: the tools take the id.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get => field ?? ScriptNames.Of(Id); init; }
    public SmartTarget? Source { get; init; }
    public SmartTarget? Target { get; init; }
}

public sealed record SmartEvent
{
    public required SmartEventType Id { get; init; }
    /// <summary>For the reader: the tools take the id.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name => ScriptNames.Of(Id);
    public int? Chance { get; init; }
    public SmartEventFlags? Flags { get; init; }
    public long? Phases { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ScriptParameters Params { get; init; }
    public IReadOnlyList<SmartAction>? Actions { get; init; }
    /// <summary>What has to be true, null = nothing.</summary>
    public IReadOnlyList<JsonElement>? Conditions { get; init; }
    /// <summary>Where it runs, null = in all of them.</summary>
    public IReadOnlyList<long>? Difficulties { get; init; }
}

public sealed record SmartScript(IReadOnlyList<SmartEvent> Events);

/// <summary>What smart_script_get returns.</summary>
public sealed record SmartScriptContent(IReadOnlyList<SmartEvent> Events, bool FromOpenDocument);

/// <summary>The arguments of smart_script_update.</summary>
public sealed record SmartScriptDraft(long EntryOrGuid, [property: JsonConverter(typeof(JsonStringEnumConverter<SmartScriptType>))] SmartScriptType ScriptType, SmartScript Script);

/// <summary>The arguments of smart_script_get.</summary>
public sealed record SmartScriptReference(long EntryOrGuid, [property: JsonConverter(typeof(JsonStringEnumConverter<SmartScriptType>))] SmartScriptType ScriptType);
