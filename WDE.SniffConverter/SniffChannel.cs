using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>A spell which a unit keeps up for some time, at the same targets</summary>
public class SniffChannel
{
    public UniversalGuid Caster { get; init; }
    public uint Spell { get; init; }
    public long From { get; init; }
    /// <summary>When it ended, the maximum when the sniff doesn't tell</summary>
    public long To { get; set; } = long.MaxValue;
    public UniversalGuid[] Targets { get; set; } = System.Array.Empty<UniversalGuid>();

    public bool IsOnAt(long time) => time >= From && time < To;
}
