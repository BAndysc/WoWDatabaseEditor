using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.Json.Serialization;

namespace WDE.PacketViewer.Extraction.Drafts.Models;

[JsonConverter(typeof(JsonStringEnumConverter<DbScriptTable>))]
public enum DbScriptTable
{
    CreatureDeath,
    CreatureMovement,
    Event,
    GoUse,
    GoTemplateUse,
    Gossip,
    QuestStart,
    QuestEnd,
    Spell,
    Relay
}

public static class DbScriptTableExtensions
{
    public static string TableName(this DbScriptTable table) => table switch
    {
        DbScriptTable.CreatureDeath => "dbscripts_on_creature_death",
        DbScriptTable.CreatureMovement => "dbscripts_on_creature_movement",
        DbScriptTable.Event => "dbscripts_on_event",
        DbScriptTable.GoUse => "dbscripts_on_go_use",
        DbScriptTable.GoTemplateUse => "dbscripts_on_go_template_use",
        DbScriptTable.Gossip => "dbscripts_on_gossip",
        DbScriptTable.QuestStart => "dbscripts_on_quest_start",
        DbScriptTable.QuestEnd => "dbscripts_on_quest_end",
        DbScriptTable.Spell => "dbscripts_on_spell",
        DbScriptTable.Relay => "dbscripts_on_relay",
        _ => throw new ArgumentOutOfRangeException(nameof(table), table, null)
    };
}

[JsonConverter(typeof(JsonStringEnumConverter<DbScriptRowKind>))]
public enum DbScriptRowKind
{
    Step,
    Wait,
    Comment,
    If
}

[JsonConverter(typeof(JsonNumberEnumConverter<DbScriptCommand>))]
public enum DbScriptCommand
{
    Talk = 0,
    Emote = 1,
    Move = 3,
    QuestExplored = 7,
    KillCredit = 8,
    RespawnObject = 9,
    Summon = 10,
    RemoveAura = 14,
    Cast = 15,
    Sound = 16,
    Despawn = 18,
    SetMovement = 20,
    Active = 21,
    Faction = 22,
    SetRun = 25,
    AttackStart = 26,
    StandState = 28,
    NpcFlags = 29,
    TerminateScript = 31,
    SendAiEvent = 35,
    Face = 36,
    MoveDynamic = 37,
    Equip = 42,
    UpdateTemplate = 44,
    StartRelay = 45,
    CastWithValues = 46,
    UnitFlags = 48
}

/// <summary>Who does the step, and to whom.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<DbScriptObject>))]
public enum DbScriptObject
{
    OriginalSource,
    OriginalTarget,
    Buddy
}

[JsonConverter(typeof(JsonStringEnumConverter<DbScriptBuddyMode>))]
public enum DbScriptBuddyMode
{
    NearestByEntry,
    ByGuid,
    ByPool,
    BySpawnGroup,
    ByStringId,
    Pet
}

public enum DbScriptFlagsMode
{
    Remove = 0,
    Add = 1
}

/// <summary>Of the movement on a path.</summary>
[Flags]
public enum DbScriptMovementFlags
{
    PassTarget = 1,
    /// <summary>The path is in waypoint_path, not one of the creature.</summary>
    WaypointPath = 2
}

public enum DbScriptForcedMovement
{
    None = 0,
    Walk = 1,
    Run = 2
}

/// <summary>The names which the editor gives to the parameters of the commands.</summary>
public static class DbScriptParameters
{
    public const string Text = "Text", Emote = "Emote", Sound = "Sound", Spell = "Spell", Run = "Run", X = "X", Y = "Y", Z = "Z", O = "O", Speed = "Speed", VerticalSpeed = "Vertical speed", MaxDistance = "Max distance", FixedDistance = "Fixed distance",
        StandState = "Stand state", NpcFlags = "NPC flags", UnitFlags = "Unit flags", Mode = "Mode", Active = "Active", Faction = "Faction", GameObject = "Gameobject", Creature = "Creature", NewCreature = "New creature", Quest = "Quest", MainHand = "Main hand", OffHand = "Off hand", Ranged = "Ranged", DespawnDelay = "Despawn delay", Relay = "Relay", ResetFacing = "Reset facing",
        RandomTemplate = "Random template", PathId = "Path id", Flags = "Flags", ForcedMovement = "Forced movement",
        SearchCreature = "Search creature", PoolId = "Pool id", SearchCondition = "Search condition", TriggerFlags = "Trigger flags",
        AiEvent = "AI event type", Radius = "Radius";

    /// <summary>Of <see cref="TriggerFlags"/>: the spell is cast like one which another spell triggers.</summary>
    public const int Triggered = 1;

    /// <param name="number">from 2, the first one is <see cref="Text"/></param>
    public static string RandomText(int number) => $"Random text {number}";
    public const int MaxTexts = 4;

    /// <param name="number">from 1</param>
    public static string RandomSpell(int number) => $"Random spell {number}";
    /// <param name="number">from 1</param>
    public static string RandomEmote(int number) => $"Random emote {number}";
    public const int MaxRandom = 4;

    public const string RespawnBuddyVariant = "Respawn the source gameobject";
    public const string ActiveSummonVariant = "Summon creature (as active object)";
    public const string UsualEquipmentVariant = "Reset to default";
    public const string JumpVariant = "Movement: Jump", WaypointVariant = "Movement: Waypoint", SplineVariant = "Movement: Spline path",
        LinearVariant = "Movement: Linear waypoint", TeleportVariant = "Teleport to position", ResetFacingVariant = "Reset facing";
}

public readonly record struct DbScriptParameter(string Name, double Value);

public sealed record DbScriptBuddy(DbScriptBuddyMode Mode, long Entry, long SearchValue)
{
    public bool? IsGameObject { get; init; }
    /// <summary>Not only the nearest one.</summary>
    public bool? AllEligible { get; init; }
}

public sealed record DbScriptRow
{
    public required DbScriptRowKind Kind { get; init; }
    public bool? InIf { get; init; }
    public long? Milliseconds { get; init; }
    /// <summary>Only of <see cref="DbScriptRowKind.If"/>.</summary>
    public long? ConditionId { get; init; }
    public string? Text { get; init; }
    public DbScriptCommand? Command { get; init; }
    /// <summary>Only when it is read.</summary>
    public string? CommandName { get; init; }
    public string? Variant { get; init; }
    public DbScriptObject? Source { get; init; }
    public DbScriptObject? Target { get; init; }
    public DbScriptBuddy? Buddy { get; init; }
    public IReadOnlyList<DbScriptParameter>? Params { get; init; }

    public static DbScriptRow Wait(long milliseconds) => new() { Kind = DbScriptRowKind.Wait, Milliseconds = milliseconds };
    public static DbScriptRow Comment(string text) => new() { Kind = DbScriptRowKind.Comment, Text = text };

    /// <summary>The same for a script whose source and target are the other way round.</summary>
    public DbScriptRow Reversed()
    {
        return Kind != DbScriptRowKind.Step ? this : this with { Source = Other(Source ?? DbScriptObject.OriginalSource), Target = Other(Target ?? DbScriptObject.OriginalTarget) };

        static DbScriptObject Other(DbScriptObject who) => who switch
        {
            DbScriptObject.OriginalSource => DbScriptObject.OriginalTarget,
            DbScriptObject.OriginalTarget => DbScriptObject.OriginalSource,
            _ => who
        };
    }

    /// <summary>0 when the parameter is not there.</summary>
    public double this[string parameter] => Params?.FirstOrDefault(p => p.Name == parameter).Value ?? 0;
}

/// <summary>The arguments of dbscript_update.</summary>
public sealed record DbScriptDraft(DbScriptTable Type, long Id, IReadOnlyList<DbScriptRow> Rows);

/// <summary>What dbscript_get returns.</summary>
public sealed record DbScriptContent(IReadOnlyList<DbScriptRow>? Rows);

/// <summary>The arguments of dbscript_get.</summary>
public sealed record DbScriptReference(DbScriptTable Type, long Id);

/// <summary>One of the texts or relays of a template, of which a script takes a random one.</summary>
public sealed record MangosRandomTemplateRow
{
    public const string Table = "dbscript_random_templates", IdColumn = "id";

    [JsonPropertyName(IdColumn)]
    public required long Id { get; init; }
    [JsonPropertyName("type")]
    public required RandomTemplate Type { get; init; }
    /// <summary>The broadcast text or the relay.</summary>
    [JsonPropertyName("target_id")]
    public required long Target { get; init; }
    [JsonPropertyName("comments")]
    public string? Comment { get; init; }
}

/// <summary>What the targets of a row of dbscript_random_templates are.</summary>
[JsonConverter(typeof(JsonNumberEnumConverter<RandomTemplate>))]
public enum RandomTemplate
{
    Text = 0,
    Relay = 1
}
