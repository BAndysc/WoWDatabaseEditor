using WDE.Common.Database;

namespace WDE.SniffRenderer.Rendering;

public readonly record struct ChatMessage(int PacketId, string Text, CreatureTextType TextType)
{
    public readonly bool IsEmpty => PacketId == 0;
}