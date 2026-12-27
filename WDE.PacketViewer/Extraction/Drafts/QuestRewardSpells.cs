using System;
using System.Collections.Generic;
using System.Linq;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>A cast of the quest giver on the player, which belongs to the reward of the quest.</summary>
public readonly record struct QuestRewardSpell(uint Quest, uint Spell, int Packet);

/// <summary>The server casts the reward spell of a quest (quest_template) from the one who takes the quest: no script does it.</summary>
public static class QuestRewardSpells
{
    /// <summary>The cast comes a moment before the message about the reward.</summary>
    private const int SameMomentMs = 100;

    public static IReadOnlyList<QuestRewardSpell> Find(IReadOnlyList<SniffEvent> events, IReadOnlyDictionary<string, SniffObjectInfo> objects, int fromPacket, int toPacket)
    {
        var rewards = events.Where(e => e is { Type: SniffEventType.QuestReward, Guid: not null, Quest: not null }).ToLookup(e => e.Guid!, e => (e.TimeMs, Quest: e.Quest!.Value));
        var result = new List<QuestRewardSpell>();
        foreach (var e in events)
            if (e is { Type: SniffEventType.SpellCast, Guid: { } giver, Spell: { } spell, Target: { } target } && e.Packet >= fromPacket && e.Packet <= toPacket &&
                objects.GetValueOrDefault(target)?.ObjectType == UniversalHighGuid.Player)
                foreach (var (time, quest) in rewards[giver])
                    if (Math.Abs(time - e.TimeMs) <= SameMomentMs)
                    {
                        result.Add(new QuestRewardSpell(quest, spell, e.Packet));
                        break;
                    }
        return result;
    }
}
