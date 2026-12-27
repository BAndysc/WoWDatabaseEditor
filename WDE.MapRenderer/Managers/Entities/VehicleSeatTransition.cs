using TheMaths;
using WDE.MpqReader.DBC;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>Way of a passenger between the ground and a seat (or two seats). Depends on nothing but the time since
/// it started, so a replay can show any moment of it.</summary>
public static class VehicleSeatTransition
{
    private const float MaxTime = 10;
    private const float DefaultDuration = 1.5f;
    // farther than that it is not a jump, the passenger was put there
    public const float MaxDistance = 100;

    /// <summary>No transition takes longer, in seconds</summary>
    public const float LongestTransition = 2 * MaxTime;

    public enum Phase
    {
        Waiting,
        Moving,
        Done
    }

    public static float GetDelay(in VehicleSeatJump jump) => Math.Clamp(jump.Delay, 0, MaxTime);

    public static float GetDuration(in VehicleSeatJump jump, float distance)
    {
        var max = jump.MaxDuration < 0.0001f ? DefaultDuration : Math.Min(jump.MaxDuration, MaxTime);
        var min = Math.Clamp(jump.MinDuration, 0, max);
        return jump.Speed > 0.0001f ? Math.Clamp(distance / jump.Speed, min, max) : max;
    }

    /// <summary>How high above the straight line the middle of the way is</summary>
    public static float GetArcHeight(in VehicleSeatJump jump, float duration)
    {
        var gravity = jump.Gravity == 0 && jump.MinArcHeight > 0 ? 0.1f : jump.Gravity;
        var height = gravity * duration * duration / 8;
        return Math.Clamp(height, jump.MinArcHeight, Math.Max(jump.MinArcHeight, jump.MaxArcHeight));
    }

    public static Phase GetPhase(in VehicleSeatJump jump, float distance, float time)
    {
        time -= GetDelay(in jump);
        return time < 0 ? Phase.Waiting : time < GetDuration(in jump, distance) ? Phase.Moving : Phase.Done;
    }

    public static float Ease(float t, bool easeIn, bool easeOut)
    {
        if (easeIn && easeOut)
            return 0.5f - 0.5f * MathF.Cos(t * MathF.PI);
        if (easeIn)
            return t * t;
        return easeOut ? 1 - (1 - t) * (1 - t) : t;
    }

    /// <param name="time">seconds since the passenger was told to change its place</param>
    /// <param name="jump">how this seat is got on or off</param>
    /// <param name="easeIn">the move starts slowly</param>
    /// <param name="easeOut">the move ends slowly</param>
    /// <param name="from">where the unit was</param>
    /// <param name="to">where it is going</param>
    public static Matrix Compute(in VehicleSeatJump jump, bool easeIn, bool easeOut, in Matrix from, in Matrix to, float time)
    {
        var start = from.Translation;
        var end = to.Translation;
        var distance = Vector3.Distance(start, end);
        switch (GetPhase(in jump, distance, time))
        {
            case Phase.Waiting:
                return from;
            case Phase.Done:
                return to;
        }

        var duration = GetDuration(in jump, distance);
        var t = duration > 0 ? (time - GetDelay(in jump)) / duration : 1;
        var blend = Ease(t, easeIn, easeOut);
        var position = Vector3.Lerp(start, end, blend);
        position.Z += 4 * t * (1 - t) * GetArcHeight(in jump, duration);

        if (!Matrix.Decompose(from, out var fromScale, out var fromRotation, out _) ||
            !Matrix.Decompose(to, out var toScale, out var toRotation, out _))
            return to;
        return Utilities.TRS(position, Quaternion.Slerp(fromRotation, toRotation, blend), Vector3.Lerp(fromScale, toScale, blend));
    }
}
