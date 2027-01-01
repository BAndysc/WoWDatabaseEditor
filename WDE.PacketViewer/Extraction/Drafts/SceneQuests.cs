using System.Collections.Generic;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Drafts;

/// <summary>The quest a scene is for.</summary>
public static class SceneQuests
{
    /// <param name="events">of the sniff</param>
    /// <param name="start">of the scene</param>
    /// <param name="toPacket">the last packet of the scene</param>
    /// <returns>the only quest for which the player gets something until the end of the scene, null = none or several</returns>
    public static uint? OnlyOne(IReadOnlyList<SniffEvent> events, SceneTrigger start, int toPacket)
    {
        uint? found = null;
        for (int i = events.FirstAt(start.TimeMs); i < events.Count && events[i].Packet <= toPacket; ++i)
            if (events[i] is { Type: SniffEventType.QuestKillCredit or SniffEventType.QuestPlaceExplored or SniffEventType.QuestObjectivesComplete, Quest: { } quest })
            {
                if (found != null && found != quest)
                    return null;
                found = quest;
            }
        return found;
    }
}
