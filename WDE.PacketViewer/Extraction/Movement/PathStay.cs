using System;
using System.Collections.Generic;

namespace WDE.PacketViewer.Extraction.Movement;

/// <summary>How long a creature stood at a place of its path.</summary>
/// <param name="Position">of the place</param>
/// <param name="Ms">one for each visit, the shortest first</param>
public sealed record PathStay(Vector3 Position, IReadOnlyList<long> Ms)
{
    /// <summary>One visit can have been disturbed.</summary>
    private const int FewestVisits = 2;
    private const int FewestDifferentVisits = 3, ManyVisits = 4, MostDifference = 2;
    /// <summary>The server looks at its creatures only now and then, and a packet can be late.</summary>
    private const long SameMs = 1500;
    /// <summary>One of so many parts: long stays differ more.</summary>
    private const int SamePart = 8;

    public int Visits => Ms.Count;

    private long Usual => Ms[Ms.Count / 2];

    /// <param name="known">the time of the point in the database</param>
    /// <returns>the time which it should have, null = it is right, or the stays differ too much to tell</returns>
    public uint? WaitInsteadOf(uint known) =>
        (Ms.Count >= FewestVisits && IsSame(Ms[0], Ms[^1]) || IsNeverThatShort(known)) && !IsSame(Usual, known) ? (uint)TimeRounding.Nearest(Usual) : null;

    /// <summary>The stays differ, but each of them is much longer. (shorter ones can be ended by something)</summary>
    private bool IsNeverThatShort(uint known) => Ms.Count >= FewestDifferentVisits && Ms[0] > known && !IsSame(Ms[0], known) && Longest <= MostDifference * Ms[0];
    /// <summary>Of many visits something can have held it once, e.g. a player who talks to it.</summary>
    private long Longest => Ms.Count >= ManyVisits ? Ms[^2] : Ms[^1];

    private static bool IsSame(long one, long other) => Math.Abs(one - other) <= Math.Max(SameMs, Math.Max(one, other) / SamePart);
}
