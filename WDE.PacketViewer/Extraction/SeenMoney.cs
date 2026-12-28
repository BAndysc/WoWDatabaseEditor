using System;

namespace WDE.PacketViewer.Extraction;

/// <summary>The money of several corpses of one creature, in copper.</summary>
public struct SeenMoney
{
    /// <summary>So many corpses show the whole range.</summary>
    private const int GoodSample = 10;
    /// <summary>The most money a creature drops is usually that many times the least.</summary>
    private const double MostPerLeast = 6;

    private ulong sum;

    public int Corpses { get; private set; }
    public uint Min { get; private set; }
    public uint Max { get; private set; }

    public readonly bool IsRangeGuessed => Corpses is > 0 and < GoodSample;

    /// <param name="coins">0 tells nothing: somebody took the money already</param>
    public void Add(uint coins)
    {
        if (coins == 0)
            return;
        Min = Corpses == 0 ? coins : Math.Min(Min, coins);
        Max = Math.Max(Max, coins);
        sum += coins;
        Corpses++;
    }

    /// <summary>What it probably drops: the seen range, for a few corpses at least the usual range around their average.</summary>
    public readonly (uint Min, uint Max) Range()
    {
        if (!IsRangeGuessed)
            return (Min, Max);
        var least = 2.0 * sum / Corpses / (1 + MostPerLeast);
        return (Math.Min(Min, Math.Max(1, (uint)Math.Round(least))), Math.Max(Max, (uint)Math.Round(least * MostPerLeast)));
    }
}
