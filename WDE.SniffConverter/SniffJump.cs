using System.Numerics;
using WowPacketParser.Proto;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Where a unit went through the air: straight to where it lands, and over that in an arc.</summary>
/// <param name="Start">when it leaves the ground, in the time of the replay</param>
/// <param name="From">where it leaves the ground</param>
/// <param name="To">where it lands</param>
/// <param name="Seconds">how long it takes, 0 = only the client knows (<see cref="Vehicle"/>)</param>
/// <param name="Height">how high over the straight line the middle of the arc is</param>
/// <param name="FlatSeconds">how long it goes straight before the arc begins</param>
public readonly record struct SniffJump(long Start, Vector3 From, Vector3 To, float Seconds, float Height, float FlatSeconds = 0)
{
    /// <summary>The vehicle which it is thrown off: how it flies is told by the seat, not by the server. Empty = it jumped by itself</summary>
    public UniversalGuid Vehicle { get; init; }
    public int Seat { get; init; }

    public long End => Start + (long)(Seconds * 1000);

    public float Distance => Vector2.Distance(new Vector2(From.X, From.Y), new Vector2(To.X, To.Y));

    /// <param name="part">how much of the time is over, 0 to 1</param>
    public Vector3 PlaceAt(float part)
    {
        var place = Vector3.Lerp(From, To, part);
        float arcSeconds = Seconds - FlatSeconds;
        if (arcSeconds <= 0)
            return place;
        float inArc = Math.Max(0, part * Seconds - FlatSeconds) / arcSeconds;
        place.Z += 4 * inArc * (1 - inArc) * Height;
        return place;
    }

    /// <param name="milliseconds">of the whole move</param>
    /// <param name="flatMilliseconds">before the arc, not of use when the move is shorter</param>
    /// <param name="start">when it leaves the ground</param>
    /// <param name="from">where it leaves the ground</param>
    /// <param name="to">where it lands</param>
    /// <param name="pull">the gravity which the server tells, in yards per second squared</param>
    public static SniffJump WithGravity(long start, Vector3 from, Vector3 to, float milliseconds, uint flatMilliseconds, float pull)
    {
        float flat = flatMilliseconds < milliseconds ? flatMilliseconds / 1000f : 0;
        float arc = milliseconds / 1000 - flat;
        return new SniffJump(start, from, to, milliseconds / 1000, MathF.Abs(pull) * arc * arc / 8, flat);
    }
}
