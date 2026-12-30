using System;
using System.Collections.Generic;
using System.Linq;

namespace WDE.PacketViewer.Extraction;

/// <summary>How much space a creature with a model takes, without the scale of the creature.</summary>
/// <param name="BoundingRadius">in yards, null = the sniff does not tell it</param>
/// <param name="CombatReach">in yards</param>
public readonly record struct ModelSize(float? BoundingRadius, float CombatReach)
{
    /// <summary>The scale of a creature is rounded in the packets.</summary>
    private const float SameShare = 0.02f;
    private const float SameYards = 0.005f;
    private const int Decimals = 4;
    /// <summary>Shares of the creatures with the same size, in percent: a spell can change the others.</summary>
    private const int MostPercent = 75;

    /// <returns>null = there is nothing to tell</returns>
    public static ModelSize? Of(float? boundingRadius, float combatReach, float scale) =>
        combatReach > 0 && scale > 0 ? new ModelSize(boundingRadius is > 0 and var radius ? Round(radius / scale) : null, Round(combatReach / scale)) : null;

    /// <summary>What is not known is no difference.</summary>
    public bool IsLike(ModelSize other) =>
        IsSame(CombatReach, other.CombatReach) && (BoundingRadius is not { } radius || other.BoundingRadius is not { } otherRadius || IsSame(radius, otherRadius));

    /// <returns>null = too many of them have another one</returns>
    public static ModelSize? Usual(IReadOnlyList<ModelSize> sizes)
    {
        if (sizes.Count == 0)
            return null;
        var usual = sizes.GroupBy(size => size).MaxBy(same => same.Count())!.Key;
        return Amounts.IsAtLeast(sizes.Count(usual.IsLike), sizes.Count, MostPercent) ? usual : null;
    }

    /// <summary>The creatures of one entry have about the same size, the ones of another entry with the model a different one: it is not of the model alone.</summary>
    /// <param name="sizes">by the entry</param>
    /// <returns>one of the entries with another size, null = all have the same</returns>
    public uint? FindOther(IEnumerable<IGrouping<uint, ModelSize>> sizes)
    {
        foreach (var ofEntry in sizes)
            if (Usual([.. ofEntry]) is { } other && !other.IsLike(this))
                return ofEntry.Key;
        return null;
    }

    private static bool IsSame(float one, float other) => MathF.Abs(one - other) <= MathF.Max(SameYards, SameShare * MathF.Max(one, other));

    private static float Round(float yards) => MathF.Round(yards, Decimals);
}
