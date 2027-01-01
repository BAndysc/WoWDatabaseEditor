using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using WDE.Common.Database;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Extraction.Extractors;

/// <summary>A quest gets a credit or is completed in the moment in which a scene begins: the same script does both.</summary>
/// <param name="Quest">the quest</param>
/// <param name="Credit">the entry which counts, null = the quest was only completed</param>
/// <param name="Packet">of the credit</param>
internal readonly record struct CreditAtStart(uint Quest, uint? Credit, int Packet)
{
    /// <summary>In two updates of the server at most.</summary>
    private const int SameMomentMs = 500;

    /// <param name="events">of the sniff</param>
    /// <param name="startMs">of the scene</param>
    /// <returns>the closest one, null = there is none</returns>
    public static CreditAtStart? Find(IReadOnlyList<SniffEvent> events, long startMs)
    {
        (SniffEvent Event, long Away)? closest = null;
        for (int i = events.FirstAt(startMs - SameMomentMs); i < events.Count && events[i].TimeMs <= startMs + SameMomentMs; ++i)
            if (events[i] is { Type: SniffEventType.QuestKillCredit or SniffEventType.QuestPlaceExplored or SniffEventType.QuestObjectivesComplete, Quest: > 0 } e && Math.Abs(e.TimeMs - startMs) is var away && !(closest?.Away <= away))
                closest = (e, away);
        return closest is var (found, _) ? new CreditAtStart(found.Quest!.Value, found.Type == SniffEventType.QuestKillCredit ? found.Id : null, found.Packet) : null;
    }

    public async Task<string> Describe(IDatabaseProvider database) => $"{await database.NamedQuest(Quest)} " +
        $"{(Credit is { } entry ? $"gets the credit {entry}" : "is completed")} in the same moment (packet {Packet}): what gives it starts the scene as well, e.g. a spell, a place which the player reaches, or the script of the creature";
}
