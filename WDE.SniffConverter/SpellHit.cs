namespace WDE.SniffRenderer.Rendering;

/// <summary>What a spell or an aura took from (or gave to) the health of a unit.</summary>
public readonly record struct SpellHit(int PacketId, uint Spell, int Amount, int Absorbed, bool Heal, bool Critical, bool Periodic)
{
    public bool IsEmpty => PacketId == 0;
}
