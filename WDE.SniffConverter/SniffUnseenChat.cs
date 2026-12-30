using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>What somebody said whom the server never showed, e.g. a yell from far away</summary>
public readonly record struct SniffUnseenChat(long Time, UniversalGuid Speaker, ChatMessage Message);
