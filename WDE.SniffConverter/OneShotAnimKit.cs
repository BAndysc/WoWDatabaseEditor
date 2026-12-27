namespace WDE.SniffRenderer.Rendering;

/// <summary>An animation kit which a unit was told to play once</summary>
public readonly record struct OneShotAnimKit(int PacketId, uint AnimKit)
{
    public readonly bool IsEmpty => PacketId == 0;
}
