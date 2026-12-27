using WDE.Common.Database;

namespace WDE.PacketViewer.Extraction.Drafts.Models;

/// <summary>How CMaNGOS says a broadcast text: the column ChatTypeID.</summary>
public enum MangosChatType
{
    Say = 0,
    Yell = 1,
    Emote = 2,
    BossEmote = 3,
    Whisper = 4,
    BossWhisper = 5,
    ZoneYell = 6,
    ZoneEmote = 7
}

public static class MangosChatTypes
{
    extension(MangosChatType type)
    {
        /// <summary>What the client is told.</summary>
        public CreatureTextType? InPackets => type switch
        {
            MangosChatType.Say => CreatureTextType.Say,
            MangosChatType.Yell or MangosChatType.ZoneYell => CreatureTextType.Yell,
            MangosChatType.Emote or MangosChatType.ZoneEmote => CreatureTextType.Emote,
            MangosChatType.BossEmote => CreatureTextType.BossEmote,
            MangosChatType.Whisper => CreatureTextType.Whisper,
            MangosChatType.BossWhisper => CreatureTextType.BossWhisper,
            _ => null
        };
    }
}
