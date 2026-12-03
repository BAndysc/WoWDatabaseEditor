namespace WDE.SniffRenderer.Rendering;

public readonly record struct OneShotEmote(int PacketId, int EmoteId)
{
    public readonly bool IsEmpty => PacketId == 0;
}