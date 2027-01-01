using System.Text.Json.Serialization;
using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Drafts.Models;

/// <summary>What a creature does without a script while it stands at a point of its path.</summary>
/// <param name="Facing">where it looks, null = as before</param>
/// <param name="WaitMs">how long it stays, null = as before</param>
public readonly record struct PathPointChange(float? Facing, uint? WaitMs);

/// <summary>Where a table of points has that.</summary>
public readonly record struct PathPointColumns(string Table, string Facing, string Wait);

/// <summary>A point of waypoint_data.</summary>
public sealed record WaypointDataRow
{
    public const string Table = "waypoint_data";
    public static readonly PathPointColumns Columns = new(Table, "orientation", "delay");

    [JsonPropertyName("id")]
    public required uint Path { get; init; }
    [JsonPropertyName("point")]
    public required int Point { get; init; }
    [JsonPropertyName("position_x")]
    public required float X { get; init; }
    [JsonPropertyName("position_y")]
    public required float Y { get; init; }
    [JsonPropertyName("position_z")]
    public required float Z { get; init; }
    [JsonPropertyName("move_type")]
    public WaypointMoveType MoveType { get; init; }
    /// <summary>In yards per second, null = the usual one, or the table doesn't have it.</summary>
    [JsonPropertyName("velocity")]
    public float? Velocity { get; init; }
    /// <summary>It goes in curves. null = the table doesn't have it.</summary>
    [JsonPropertyName("smoothTransition")]
    public int? SmoothTransition { get; init; }
}

[JsonConverter(typeof(JsonNumberEnumConverter<WaypointMoveType>))]
public enum WaypointMoveType
{
    Walk = 0,
    Run = 1
}

/// <summary>A point of waypoints, the paths of SmartAI.</summary>
public sealed record SmartWaypointRow
{
    public const string Table = "waypoints";

    [JsonPropertyName("entry")]
    public required uint Path { get; init; }
    [JsonPropertyName("pointid")]
    public required int Point { get; init; }
    [JsonPropertyName("position_x")]
    public required float X { get; init; }
    [JsonPropertyName("position_y")]
    public required float Y { get; init; }
    [JsonPropertyName("position_z")]
    public required float Z { get; init; }
    /// <summary>Yards in a second. Only where the table has it.</summary>
    [JsonPropertyName("velocity")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? Velocity { get; init; }
    /// <summary>1 = it does not stop at the point. Only where the table has it.</summary>
    [JsonPropertyName("smoothTransition")]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? SmoothTransition { get; init; }
}

public sealed record WaypointPathRow
{
    public const string Table = "waypoint_path";

    [JsonPropertyName(nameof(PathId))]
    public required uint PathId { get; init; }
    [JsonPropertyName(nameof(MoveType))]
    public required WaypointMoveType MoveType { get; init; }
    /// <summary>See <see cref="IWaypointPathHeader"/></summary>
    [JsonPropertyName(nameof(Flags))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int Flags { get; init; }
    [JsonPropertyName(nameof(Velocity))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? Velocity { get; init; }
}

public sealed record WaypointPathNodeRow
{
    public const string Table = "waypoint_path_node";
    public static readonly PathPointColumns Columns = new(Table, "Orientation", "Delay");

    [JsonPropertyName(nameof(PathId))]
    public required uint PathId { get; init; }
    [JsonPropertyName(nameof(NodeId))]
    public required int NodeId { get; init; }
    [JsonPropertyName("PositionX")]
    public required float X { get; init; }
    [JsonPropertyName("PositionY")]
    public required float Y { get; init; }
    [JsonPropertyName("PositionZ")]
    public required float Z { get; init; }
}

/// <summary>A point of waypoint_path of CMaNGOS.</summary>
public sealed record MangosWaypointRow
{
    public const string Table = "waypoint_path";

    [JsonPropertyName(nameof(PathId))]
    public required long PathId { get; init; }
    [JsonPropertyName(nameof(Point))]
    public required int Point { get; init; }
    [JsonPropertyName("PositionX")]
    public required float X { get; init; }
    [JsonPropertyName("PositionY")]
    public required float Y { get; init; }
    [JsonPropertyName("PositionZ")]
    public required float Z { get; init; }
    /// <summary>In dbscripts_on_creature_movement, 0 = none.</summary>
    [JsonPropertyName(nameof(ScriptId))]
    public long ScriptId { get; init; }
}

/// <summary>A point of any path of CMaNGOS as it is in a draft: with what matters for the times of a scene.</summary>
public sealed record MangosPathPoint
{
    /// <summary>0 = not in the table.</summary>
    [JsonPropertyName(nameof(Entry))]
    public uint Entry { get; init; }
    [JsonPropertyName(nameof(PathId))]
    public long PathId { get; init; }
    [JsonPropertyName(nameof(Point))]
    public int Point { get; init; }
    [JsonPropertyName("PositionX")]
    public float X { get; init; }
    [JsonPropertyName("PositionY")]
    public float Y { get; init; }
    [JsonPropertyName("PositionZ")]
    public float Z { get; init; }
    /// <summary>In milliseconds.</summary>
    [JsonPropertyName(nameof(WaitTime))]
    public int WaitTime { get; init; }
    /// <summary>In dbscripts_on_creature_movement, 0 = none.</summary>
    [JsonPropertyName(nameof(ScriptId))]
    public long ScriptId { get; init; }
}

/// <summary>The paths which creatures walk on their own (CMaNGOS).</summary>
public static class MangosMovementTables
{
    public const string OfSpawn = "creature_movement", OfEntry = "creature_movement_template", OfFormation = "waypoint_path", ScriptId = "ScriptId";
    /// <summary>All of the tables have the same ones.</summary>
    public static PathPointColumns ColumnsOf(string table) => new(table, "Orientation", "WaitTime");
    /// <summary>The path of an entry which its spawns walk without a script.</summary>
    public const int DefaultPath = 0;
}
