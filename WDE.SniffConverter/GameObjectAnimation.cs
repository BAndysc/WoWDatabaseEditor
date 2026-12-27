namespace WDE.SniffRenderer.Rendering;

/// <summary>One of its own animations which a gameobject was told to play once</summary>
public readonly record struct GameObjectAnimation(int PacketId, int Animation)
{
    public readonly bool IsEmpty => PacketId == 0;
}
