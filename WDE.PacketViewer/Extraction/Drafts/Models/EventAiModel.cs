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
    SpellHit = 8,
    Range = 9,
    Spawned = 11,
    FriendlyHealth = 14,
    FriendlyMissingBuff = 16,
    /// <summary>A timer in and out of combat.</summary>
    Timer = 29
}

[JsonConverter(typeof(JsonNumberEnumConverter<EventAiActionType>))]
public enum EventAiActionType
{
    None = 0,
    Text = 1,
    Sound = 4,
    Emote = 5,
    RandomSound = 9,
    RandomEmote = 10,
    Cast = 11,
    SetPhase = 22,
    ChangePhase = 23,
    Evade = 24,
    Flee = 25,
    RandomPhase = 30,
    RandomPhaseOfRange = 31,
    Die = 37,
    Despawn = 41,
    StartRelayScript = 53,
    /// <summary>A text, its target and a random template of texts, which is used instead of the text.</summary>
    TextOfTemplate = 54,
    SetRangedMode = 57
}

public enum EventAiTarget
{
    Self = 0,
    Victim = 1,
    Random = 4,
    RandomNotTop = 5,
    Invoker = 6,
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
    /// <summary>One of its actions, not all.</summary>
    RandomAction = 0x20,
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
    AuraNotPresent = 0x20,
    MainSpell = 0x100,
    PlayerOnly = 0x200
}

/// <summary>What eventai_get returns.</summary>
public sealed record EventAiContent(EventAiScript Script, bool FromOpenDocument);

/// <summary>The arguments of eventai_get.</summary>
public sealed record EventAiReference(long EntryOrGuid);

public sealed record EventAiAction(EventAiActionType Id, [property: JsonConverter(typeof(ScriptParametersConverter.Indexed)), JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ScriptParameters Params = default);

public sealed record EventAiEvent
{
    public const int MaxActions = 3;
    public const int Always = 100;

    public required EventAiEventType Id { get; init; }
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
