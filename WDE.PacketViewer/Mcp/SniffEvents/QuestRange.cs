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

    /// <summary>It was given up, or the sniff ends before the reward.</summary>
    private static int? EndWithoutReward(IReadOnlyList<SniffEvent> events, uint quest) =>
        events.LastOrDefault(e => e.Quest == quest) is { } last ? events.LastOrDefault(e => e.TimeMs <= last.TimeMs + AfterLastStepMs)?.Packet : null;

    /// <summary>What the last step starts is over so soon after it.</summary>
    private const int AfterLastStepMs = 60_000;

    /// <summary>What the reader has to know, null = nothing.</summary>
    public string? Note => (Accept, Rewarded) switch
    {
        (null, not null) => "The sniff has no accept of the quest: the player had it before, or it accepts itself. The range begins with the first packet of the quest",
        (_, null) => "The quest is not rewarded in this sniff: it was given up, or the sniff ends before. The range ends a minute after the last packet of the quest",
        _ => null
    };

    public static QuestRange Find(SniffQuestSummaryInput input, IReadOnlyList<SniffEvent> events)
    {
        if (input.Quest is not { } quest)
            return input is { FromPacket: { } first, ToPacket: { } last } ? new QuestRange(first, last) : throw new McpToolException("Give a quest or fromPacket + toPacket");

        var from = input.FromPacket ?? 0;
        var accept = FirstOf(SniffEventType.QuestAccept);
        // (one which accepts itself, or which the player had before the sniff)
        var start = accept ?? events.FirstOrDefault(e => e.Quest == quest);
        if (start == null && input.FromPacket == null)
            throw new McpToolException($"Nothing in this sniff belongs to the quest {quest} - give fromPacket/toPacket (e.g. from the 'Quest packet ranges' dumper)");
        from = input.FromPacket ?? start!.Packet;
        var rewarded = FirstOf(SniffEventType.QuestReward)?.Packet;
        return new QuestRange(from, input.ToPacket ?? EndAfter(events, rewarded) ?? EndWithoutReward(events, quest) ?? from, accept, FirstOf(SniffEventType.QuestObjectivesComplete)?.Packet, rewarded);

        SniffEvent? FirstOf(SniffEventType type) => events.FirstOrDefault(e => e.Type == type && e.Quest == quest && e.Packet >= from);
    }
}
