using System.Collections.Generic;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Processing.Processors.Utils;

/// <summary>Who gave the quests of a sniff. When a quest is accepted automatically the client does not tell the giver, only the window with the details
/// had it, and it says that the quest is accepted each time the window is closed.</summary>
public sealed class QuestStarters
{
    private readonly Dictionary<uint, UniversalGuid> starters = new();
    private readonly HashSet<uint> accepted = new();

    /// <summary>The player sees the details of the quest.</summary>
    public void Offered(uint quest, UniversalGuid giver) => starters[quest] = giver;

    /// <param name="quest">which the player accepts</param>
    /// <param name="told">the giver by the packet</param>
    /// <param name="giver">null = not known</param>
    /// <returns>false = it was accepted before, the window is only closed once more</returns>
    public bool Accept(uint quest, UniversalGuid told, out UniversalGuid? giver)
    {
        var isAutomatic = told.Type == UniversalHighGuid.Null;
        giver = !isAutomatic ? told : starters.TryGetValue(quest, out var starter) ? starter : null;
        return accepted.Add(quest) || !isAutomatic;
    }
}
