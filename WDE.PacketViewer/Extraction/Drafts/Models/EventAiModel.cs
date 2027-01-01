using System;
using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace WDE.PacketViewer.Extraction.Drafts.Models;

[JsonConverter(typeof(JsonNumberEnumConverter<EventAiEventType>))]
public enum EventAiEventType
{
    TimerInCombat = 0,
    TimerOutOfCombat = 1,
    Health = 2,
    Aggro = 4,
    Death = 6,
    /// <summary>It leaves a fight and goes home.</summary>
    Evade = 7,
    SpellHit = 8,
    Range = 9,
    Spawned = 11,
    FriendlyHealth = 14,
    FriendlyMissingBuff = 16,
    /// <summary>The number is a row of EmotesText.</summary>
    ReceiveEmote = 22,
    SummonedDies = 25,
    /// <summary>A timer in and out of combat.</summary>
    Timer = 29,
    /// <summary>Of <see cref="EventAiActionType.SendAiEvent"/>, with the same invoker.</summary>
    ReceiveAiEvent = 30
}

[JsonConverter(typeof(JsonNumberEnumConverter<EventAiActionType>))]
public enum EventAiActionType
{
    None = 0,
    Text = 1,
    SetFaction = 2,
    Morph = 3,
    Sound = 4,
    Emote = 5,
    RandomSound = 9,
    RandomEmote = 10,
    Cast = 11,
    Summon = 12,
    ChangeThreat = 13,
    ChangeThreatOfAll = 14,
    QuestEvent = 15,
    CastEvent = 16,
    SetUnitField = 17,
    SetUnitFlag = 18,
    RemoveUnitFlag = 19,
    AutoAttack = 20,
    CombatMovement = 21,
    SetPhase = 22,
    ChangePhase = 23,
    Evade = 24,
    Flee = 25,
    QuestEventForAll = 26,
    CastEventForAll = 27,
    RemoveAuras = 28,
    RangedMovement = 29,
    RandomPhase = 30,
    RandomPhaseOfRange = 31,
    SummonAtPlace = 32,
    KillCredit = 33,
    SetInstanceData = 34,
    UpdateTemplate = 36,
    Die = 37,
    ZoneCombatPulse = 38,
    CallForHelp = 39,
    SetSheath = 40,
    Despawn = 41,
    PreventDeath = 42,
    Mount = 43,
    ChancedText = 44,
    SendAiEvent = 45,
    SetSentAiEvents = 46,
    SetStandState = 47,
    ChangeMovement = 48,
    SetReactState = 50,
    PauseWaypoints = 51,
    InterruptSpell = 52,
    StartRelayScript = 53,
    /// <summary>A text, its target and a random template of texts, which is used instead of the text.</summary>
    TextOfTemplate = 54,
    StartAttack = 55,
    DespawnGuardians = 56,
    SetRangedMode = 57,
    SetWalk = 58,
    SetFacing = 59,
    SetSpellSet = 60,
    SetImmobilized = 61,
    SetDespawnAggregation = 62,
    SetImmunitySet = 63,
    SetFollowMovement = 64,
    Retreat = 65
}

public enum EventAiTarget
{
    Self = 0,
    Victim = 1,
    Random = 4,
    RandomNotTop = 5,
    Invoker = 6,
    /// <summary>Of the AI event.</summary>
    EventSender = 10,
    /// <summary>The one who summoned it.</summary>
    Spawner = 11,
    /// <summary>The one the event found.</summary>
    EventTarget = 12,
    None = 15
}

[Flags]
[JsonConverter(typeof(JsonNumberEnumConverter<EventAiEventFlags>))]
public enum EventAiEventFlags
{
    None = 0,
    Repeatable = 0x1,
    Difficulty0 = 0x2,
    Difficulty1 = 0x4,
    Difficulty2 = 0x8,
    Difficulty3 = 0x10,
    /// <summary>In one of these. Outside of dungeons only the first one counts.</summary>
    Difficulties = Difficulty0 | Difficulty1 | Difficulty2 | Difficulty3,
    /// <summary>One of its actions, not all.</summary>
    RandomAction = 0x20,
    /// <summary>Servers which are built for release skip it.</summary>
    DebugOnly = 0x80,
    /// <summary>Only while <see cref="EventAiActionType.SetRangedMode"/> is on and the creature stays away from its enemy.</summary>
    RangedModeOnly = 0x100,
    /// <summary>The event waits until the cast succeeds.</summary>
    CombatAction = 0x400
}

[Flags]
public enum EventAiCastFlags
{
    None = 0,
    Triggered = 0x2,
    /// <summary>The target casts it on itself.</summary>
    ByTarget = 0x10,
    AuraNotPresent = 0x20,
    MainSpell = 0x100,
    PlayerOnly = 0x200
}

/// <summary>What eventai_get returns.</summary>
public sealed record EventAiContent(EventAiScript Script, bool FromOpenDocument);

/// <summary>The arguments of eventai_get.</summary>
public sealed record EventAiReference(long EntryOrGuid);

public sealed record EventAiAction(EventAiActionType Id, [property: JsonConverter(typeof(ScriptParametersConverter.Indexed)),
    JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ScriptParameters Params = default)
{
    /// <summary>For the reader: the tools take the id.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get => field ?? ScriptNames.Of(Id); init; }
}

public sealed record EventAiEvent
{
    public const int MaxActions = 3;
    public const int Always = 100;

    public required EventAiEventType Id { get; init; }
    /// <summary>For the reader: the tools take the id.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name => ScriptNames.Of(Id);
    public int? Chance { get; init; }
    public EventAiEventFlags? Flags { get; init; }
    /// <summary>The phases it does not happen in.</summary>
    public long? PhaseMask { get; init; }
    [JsonConverter(typeof(ScriptParametersConverter.Indexed))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ScriptParameters Params { get; init; }
    public IReadOnlyList<EventAiAction>? Actions { get; init; }
}

public sealed record EventAiScript(IReadOnlyList<EventAiEvent> Events);

/// <summary>The arguments of eventai_update, and what eventai_get returns.</summary>
public sealed record EventAiDraft(long EntryOrGuid, EventAiScript Script);
