using System.Text.Json.Serialization;

namespace WDE.PacketViewer.Extraction.Drafts.Models;

/// <summary>A point of waypoint_data.</summary>
public sealed record WaypointDataRow
{
    public const string Table = "waypoint_data";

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
    [JsonPropertyName(nameof(Velocity))]
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public float? Velocity { get; init; }
}

public sealed record WaypointPathNodeRow
{
    public const string Table = "waypoint_path_node";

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
}
