namespace WDE.QueryGenerators.Models;

/// <summary>The quest's "request items" texts (what the quest giver says while the quest is in progress), as
/// sniffed. Null fields are unchanged. <see cref="IsNew"/>: the core has no data for the quest yet.</summary>
public struct QuestRequestItemsDiff
{
    public uint Id { get; init; }
    public string? Title { get; init; }
    public bool IsNew { get; init; }
    public string? CompletionText { get; init; }
    public int? EmoteOnComplete { get; init; }
    public int? EmoteOnIncomplete { get; init; }
}
