namespace WDE.SniffRenderer.Rendering;

/// <summary>What a gameobject was told to play: one of its own animations (once), that of going away, or an anim kit</summary>
public readonly record struct GameObjectAnimation(int PacketId, int Animation, uint AnimKit = 0, bool Maintain = false)
{
    /// <summary>Not one of its own: it goes away</summary>
    public const int Despawn = -1;

    public readonly bool IsDespawn => !IsEmpty && AnimKit == 0 && Animation == Despawn;

    public readonly bool IsEmpty => PacketId == 0;
}
