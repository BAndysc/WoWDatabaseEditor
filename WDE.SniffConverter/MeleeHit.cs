using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>One swing of a weapon, the same value is kept by both sides.</summary>
public readonly record struct MeleeHit(int PacketId, bool OffHand, bool NoAnimation, bool Critical, int Damage, MeleeVictimState VictimState)
{
    public bool IsEmpty => PacketId == 0;
}
