using System.Collections.Generic;
using System.Text.Json.Serialization;

namespace WDE.PacketViewer.Extraction.Drafts.Models;

[JsonConverter(typeof(JsonStringEnumConverter<TableOperation>))]
public enum TableOperation
{
    Insert,
    Update
}

/// <summary>The arguments of table_change for numbers in one row.</summary>
public sealed record TableUpdateDraft<TValue>(string Table, IReadOnlyList<long> Key, IReadOnlyDictionary<string, TValue> Fields) where TValue : struct
{
    public TableOperation Operation => TableOperation.Update;
}

/// <summary>The arguments of table_change for new rows.</summary>
public sealed record TableInsertDraft<TRow>(string Table, IReadOnlyList<TRow> Rows)
{
    public TableOperation Operation => TableOperation.Insert;
}

public sealed record CreatureTextRow
{
    public const string Table = "creature_text";

    [JsonPropertyName("CreatureID")]
    public required uint Entry { get; init; }
    [JsonPropertyName("GroupID")]
    public required long Group { get; init; }
    [JsonPropertyName("ID")]
    public required long Id { get; init; }
    [JsonPropertyName(nameof(Text))]
    public required string Text { get; init; }
    [JsonPropertyName(nameof(Type))]
    public required int Type { get; init; }
    [JsonPropertyName(nameof(Language))]
    public required int Language { get; init; }
    [JsonPropertyName(nameof(Probability))]
    public int Probability { get; init; } = 100;
    [JsonPropertyName(nameof(Emote))]
    public required uint Emote { get; init; }
    [JsonPropertyName(nameof(Sound))]
    public required uint Sound { get; init; }
    [JsonPropertyName(nameof(BroadcastTextId))]
    public required uint BroadcastTextId { get; init; }
}
