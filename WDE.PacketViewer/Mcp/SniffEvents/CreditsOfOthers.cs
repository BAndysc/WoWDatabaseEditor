using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>The credits for other quests which the player had at the same time: only the first one of each objective is a step of its own.</summary>
public sealed class CreditsOfOthers
{
    private readonly record struct Objective(uint Quest, uint? Id);
    private readonly record struct Credits(SniffEvent First, SniffEvent Last, int Count);

    private readonly Dictionary<Objective, Credits> credits;

    private CreditsOfOthers(Dictionary<Objective, Credits> credits) => this.credits = credits;

    /// <param name="window">the events</param>
    /// <param name="quest">which the reader wants to know about, null = all of them</param>
    public static CreditsOfOthers Of(IEnumerable<SniffEvent> window, uint? quest) => new(quest == null ? []
        : window.Where(e => e.Type == SniffEventType.QuestKillCredit && e.Quest != null && e.Quest != quest).GroupBy(e => new Objective(e.Quest!.Value, e.Id))
            .ToDictionary(same => same.Key, same => new Credits(same.First(), same.Last(), same.Count())));

    private Credits? Find(SniffEvent e) => e is { Type: SniffEventType.QuestKillCredit, Quest: { } quest } && credits.TryGetValue(new Objective(quest, e.Id), out var found) ? found : null;

    /// <summary>The first one tells about it.</summary>
    public bool IsRepeated(SniffEvent e) => Find(e) is { } found && found.First != e;

    /// <returns>what comes after the first one, empty = nothing</returns>
    public string RestOf(SniffEvent e) => Find(e) is { Count: > 1 } found ? $", then {found.Count - 1} more until {found.Last.Count}/{found.Last.Required} (packet {found.Last.Packet})" : "";
}
