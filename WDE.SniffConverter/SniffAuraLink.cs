using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>An aura which somebody else put on a unit: what ties the two, e.g. with a chain or a beam between them.</summary>
public sealed class SniffAuraLink
{
    public const long StillOn = long.MaxValue;

    public UniversalGuid Owner;
    public UniversalGuid Caster;
    public uint Spell;
    /// <summary>Milliseconds since the start of the sniff</summary>
    public long From;
    public long To = StillOn;

    public bool IsOnAt(long time) => time >= From && time < To;
}
