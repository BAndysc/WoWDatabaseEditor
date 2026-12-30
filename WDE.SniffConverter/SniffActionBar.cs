using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>A button of an action bar. Position counts from 0.</summary>
public readonly record struct SniffActionButton(int Position, uint Spell);

/// <summary>The bar which the player has for somebody else: the vehicle it steers, who it controls, or its pet.</summary>
public sealed record SniffActionBar(UniversalGuid Unit, IReadOnlyList<SniffActionButton> Buttons);

public enum SniffCooldownKind
{
    /// <summary>The server told for how long</summary>
    Told,
    /// <summary>It is as long as the client's data of the spell says</summary>
    Begins,
    /// <summary>The spell is ready again</summary>
    Cleared
}

/// <summary>What the server told of the cooldown of a spell of somebody.</summary>
/// <remarks>Unit is empty when the server only said that it is of the bar, and not of the player.</remarks>
public readonly record struct SniffCooldown(long Time, UniversalGuid Unit, uint Spell, SniffCooldownKind Kind, uint Duration);
