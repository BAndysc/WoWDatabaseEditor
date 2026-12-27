using WowPacketParser.Proto;

namespace WDE.PacketViewer.Utils;

public static class ChatExtensions
{
    // the languages by which addons talk to each other: since 8.x and before
    private const int LanguageAddon = 183;
    private const int LanguageAddonLogged = 184;
    private const int LanguageAddonOld = -1;
    private const int LanguageAddonOldByte = 255; // the same, for the clients which send it in one byte (e.g. 7.x)

    /// <summary>Data which addons send to each other, nobody in the game sees it.</summary>
    public static bool IsAddonMessage(this in PacketChat packet) => packet.Language is LanguageAddon or LanguageAddonLogged or LanguageAddonOld or LanguageAddonOldByte;
}
