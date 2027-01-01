using WowPacketParser.Proto;

namespace WDE.PacketViewer.Processing.Processors.Utils;

public static class QuestCredits
{
    /// <summary>Instead of an entry.</summary>
    private const uint NoEntry = uint.MaxValue;

    /// <summary>The player came to the place which the quest wants, nobody was killed: 3.x tells it with the same packet.</summary>
    public static bool IsOfPlace(this in PacketQuestAddKillCredit packet) => packet.KillCredit == NoEntry;
}
