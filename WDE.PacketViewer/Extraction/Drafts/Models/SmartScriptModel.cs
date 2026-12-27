using System;
using System.Collections.Generic;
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
    SpellHit = 8,
    Range = 9,
    FriendlyMissingBuff = 16,
    AcceptedQuest = 19,
    RewardQuest = 20,
    DataSet = 38,
    AreaTrigger = 46,
    JustSummoned = 54,
    GossipSelect = 62,
    GossipHello = 64,
    SpellClick = 73,
    FriendlyHealth = 74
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
    SetEmoteState = 17,
    FleeForAssist = 25,
    Despawn = 41,
    SetData = 45,
    SetRun = 59,
    SetOrientation = 66,
    MoveToPosition = 69,
    CallTimedActionList = 80,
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
    InvokerCast = 134,
    /// <summary>Only in the editor: a pause in an inline list.</summary>
    After = 9996,
    /// <summary>Only in the editor: the actions after it are a timed action list.</summary>
    BeginInlineActionList = 9997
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
    ClosestCreature = 19,
    ClosestPlayer = 21
}

[Flags]
[JsonConverter(typeof(JsonNumberEnumConverter<SmartEventFlags>))]
public enum SmartEventFlags
{
    None = 0,
    NotRepeatable = 0x1
}

[Flags]
public enum SmartCastFlags
{
    None = 0,
    Triggered = 0x2,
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

public enum SmartSummonType
{
    TimedOrDeadDespawn = 1
}

public sealed record SmartTarget(SmartTargetType Id, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ScriptParameters Params = default)
{
    public double? X { get; init; }
    public double? Y { get; init; }
    public double? Z { get; init; }
    public double? O { get; init; }

    public static SmartTarget At(float x, float y, float z, float o) => new(SmartTargetType.Position) { X = x, Y = y, Z = z, O = o };
}

public sealed record SmartAction(SmartActionType Id, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] ScriptParameters Params = default)
{
    /// <summary>Only when it is read.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Name { get; init; }
    public SmartTarget? Source { get; init; }
    public SmartTarget? Target { get; init; }
}

public sealed record SmartEvent
{
    public required SmartEventType Id { get; init; }
    public int? Chance { get; init; }
    public SmartEventFlags? Flags { get; init; }
    public long? Phases { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public ScriptParameters Params { get; init; }
    public IReadOnlyList<SmartAction>? Actions { get; init; }
}

public sealed record SmartScript(IReadOnlyList<SmartEvent> Events);

/// <summary>What smart_script_get returns.</summary>
public sealed record SmartScriptContent(IReadOnlyList<SmartEvent> Events, bool FromOpenDocument);

/// <summary>The arguments of smart_script_update.</summary>
public sealed record SmartScriptDraft(long EntryOrGuid, [property: JsonConverter(typeof(JsonStringEnumConverter<SmartScriptType>))] SmartScriptType ScriptType, SmartScript Script);

/// <summary>The arguments of smart_script_get.</summary>
public sealed record SmartScriptReference(long EntryOrGuid, [property: JsonConverter(typeof(JsonStringEnumConverter<SmartScriptType>))] SmartScriptType ScriptType);
