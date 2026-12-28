using System.Collections.Generic;
using System.Linq;
using WDE.Common.Services.Mcp;

namespace WDE.PacketViewer.Mcp.SniffEvents;

/// <summary>The packets of a quest in a sniff.</summary>
/// <param name="From">the first packet</param>
/// <param name="To">the last one</param>
/// <param name="Accept">null = not known, or no quest</param>
/// <param name="Completed">the packet, null = it was not completed</param>
/// <param name="Rewarded">the packet, null = it was not rewarded</param>
internal readonly record struct QuestRange(int From, int To, SniffEvent? Accept = null, int? Completed = null, int? Rewarded = null)
{
    /// <summary>What the reward starts begins so soon after it.</summary>
    private const int AfterRewardMs = 5000;

    /// <summary>With the answer to the reward, but without what the player does next.</summary>
    private static int? EndAfter(IReadOnlyList<SniffEvent> events, int? rewarded)
    {
        if (rewarded is not { } end)
            return null;
        long? rewardedAt = null;
        foreach (var e in events)
            if (e.Packet == rewarded)
                rewardedAt = e.TimeMs;
            else if (e.TimeMs - rewardedAt > AfterRewardMs || rewardedAt != null && e.Type is SniffEventType.QuestAccept or SniffEventType.QuestReward or SniffEventType.GossipSelect && e.Packet > rewarded)
                break;
            else if (rewardedAt != null)
                end = e.Packet;
        return end;
    }

    public static QuestRange Find(SniffQuestSummaryInput input, IReadOnlyList<SniffEvent> events)
    {
        if (input.Quest is not { } quest)
            return input is { FromPacket: { } first, ToPacket: { } last } ? new QuestRange(first, last) : throw new McpToolException("Give a quest or fromPacket + toPacket");

        var from = input.FromPacket ?? 0;
        var accept = FirstOf(SniffEventType.QuestAccept);
        if (accept == null && input.FromPacket == null)
            throw new McpToolException($"Quest {quest} is not accepted in this sniff - give fromPacket/toPacket (e.g. from the 'Quest packet ranges' dumper)");
        from = input.FromPacket ?? accept!.Packet;
        var rewarded = FirstOf(SniffEventType.QuestReward)?.Packet;
        return new QuestRange(from, input.ToPacket ?? EndAfter(events, rewarded) ?? events.LastOrDefault()?.Packet ?? from, accept, FirstOf(SniffEventType.QuestObjectivesComplete)?.Packet, rewarded);

        SniffEvent? FirstOf(SniffEventType type) => events.FirstOrDefault(e => e.Type == type && e.Quest == quest && e.Packet >= from);
    }
}
