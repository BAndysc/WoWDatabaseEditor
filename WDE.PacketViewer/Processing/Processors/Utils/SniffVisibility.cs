using System;

namespace WDE.PacketViewer.Processing.Processors.Utils;

/// <summary>From how far the player of a sniff sees others. The server tells of somebody when they come into the
/// range of the player: how far from the player they are at that moment, counted over a whole sniff, piles up just
/// under one distance and ends there. Some things are seen from much further away: they make a second pile.</summary>
public sealed class SniffVisibility
{
    private const float Step = 5;
    /// <summary>No server shows anything from further away: then it looked from another place than the one of the player, e.g. in a cinematic or before a teleport.</summary>
    public const float Farthest = 800;
    // too few sightings say nothing
    private const int FewestSightings = 30;
    // a pile ends where less than this much of its top is left
    private const float EndOfPile = 0.2f;
    // what is seen from further away is at least this much further
    private const float GapToFar = 50;

    /// <summary>A sighting from this far is one of something which is seen from far away (only when
    /// <see cref="Range"/> is known)</summary>
    public bool IsFar(float distance) => Range is > 0 and var range && distance >= range + GapToFar;

    private readonly int[] sightings = new int[(int)(Farthest / Step)];

    private readonly int[] leavings = new int[(int)(Farthest / Step)];

    /// <summary>Something which stands still went out of the range of the player, this far from it</summary>
    public void AddLeaving(float distance)
    {
        if (distance >= 0 && distance < Farthest)
            leavings[(int)(distance / Step)]++;
    }

    /// <summary>From how far on things went out of the range of the player: the server notices that somebody is
    /// out of range a bit late, so this pile begins at the range and trails off behind it. 0 when the sniff
    /// doesn't tell.</summary>
    public float LeavingRange
    {
        get
        {
            int to = leavings.Length;
            int top = 0, count = 0;
            for (int i = 0; i < to; ++i)
            {
                count += leavings[i];
                if (leavings[i] > leavings[top])
                    top = i;
            }
            if (count < FewestSightings)
                return 0;
            int start = top;
            while (start > 0 && leavings[start - 1] >= leavings[top] * EndOfPile)
                start--;
            return start * Step;
        }
    }

    /// <summary>The sightings of another sniff are counted in</summary>
    public void Add(SniffVisibility other)
    {
        for (int i = 0; i < sightings.Length; ++i)
        {
            sightings[i] += other.sightings[i];
            leavings[i] += other.leavings[i];
        }
        for (int i = 0; i < yards.Length; ++i)
            yards[i] += other.yards[i];
    }

    /// <summary>Somebody came into the range of the player, this far from it (along the ground)</summary>
    public void Add(float distance)
    {
        if (distance >= 0 && distance < Farthest)
        {
            sightings[(int)(distance / Step)]++;
            yards[(int)distance]++;
        }
    }

    // The same sightings yard by yard. Where a pile ends is found in the wider steps (a yard alone holds too few
    // to tell a pile from a chance), and then looked at more closely: the server tells of somebody the first time
    // it looks after they came into range, so all of them are at the range or a bit inside of it, never outside,
    // and the pile ends at the range like a cliff. (A few are past it: the place of the player is a moment old.)
    private readonly int[] yards = new int[(int)Farthest];
    // a yard belongs to the pile when it holds this much of what a yard of the top of the pile holds
    private const float EndOfPileInYards = 0.3f;

    /// <param name="end">where the pile ends in the wider steps, in yards</param>
    /// <param name="top">how many sightings the fullest of the wider steps of the pile holds</param>
    private float EndToTheYard(float end, int top)
    {
        float fewest = top / Step * EndOfPileInYards;
        int last = Math.Min(yards.Length - 1, (int)(end + Step) - 1);
        int first = Math.Max(1, (int)(end - Step));
        // (two yards in a row: one alone can be a chance)
        for (int yard = last; yard >= first; --yard)
        {
            if (yards[yard] >= fewest && yards[yard - 1] >= fewest)
                return yard + 1;
        }
        return end;
    }

    /// <summary>From how far most are seen, in yards; 0 when the sniff doesn't tell</summary>
    public float Range => EndOfPileIn(0, sightings.Length);

    /// <summary>From how far the things which are seen from far away are seen; 0 when the sniff has none</summary>
    public float FarRange => Range is > 0 and var range ? EndOfPileIn((int)((range + GapToFar) / Step), sightings.Length, TopOf(0, sightings.Length) * SmallestFarPile) : 0;

    // a second pile is one only when its top is at least this much of the top of the first: a few stray sightings
    // spread over hundreds of yards are none
    private const float SmallestFarPile = 0.05f;

    private int TopOf(int from, int to)
    {
        int top = 0;
        for (int i = from; i < to; ++i)
            top = Math.Max(top, sightings[i]);
        return top;
    }

    private float EndOfPileIn(int from, int to, float smallestTop = 0)
    {
        int top = from, count = 0;
        for (int i = from; i < to; ++i)
        {
            count += sightings[i];
            if (sightings[i] > sightings[top])
                top = i;
        }
        if (count < FewestSightings || from >= to || sightings[top] < smallestTop)
            return 0;
        int end = top;
        while (end + 1 < to && sightings[end + 1] >= sightings[top] * EndOfPile)
            end++;
        return EndToTheYard((end + 1) * Step, sightings[top]);
    }
}
