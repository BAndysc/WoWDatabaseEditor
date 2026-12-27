using TheMaths;

namespace WDE.MapRenderer.Managers.Effects;

/// <summary>Where a missile is on its way</summary>
public static class MissileFlight
{
    // steeper than that it would fly into the sky
    private const float MaxPitch = 1.4f;

    /// <summary>How high above the straight line the middle of the way is, for a missile which starts in this angle and
    /// falls so that it lands in the target</summary>
    public static float ArcHeight(Vector3 from, Vector3 to, float pitch)
    {
        var way = to - from;
        float horizontal = MathF.Sqrt(way.X * way.X + way.Y * way.Y);
        // at the start it goes up this much more than the straight line does, the half of the way is a quarter of it
        float above = MathF.Tan(Math.Clamp(pitch, -MaxPitch, MaxPitch)) * horizontal - way.Z;
        return MathF.Max(above / 4, 0);
    }

    // what goes less than this is not a missile but something which is shown in a place for a time
    private const float ShortWay = 2;

    /// <summary>Whether it stays in its place more or less: such a one is not turned to where it goes</summary>
    public static bool StaysInPlace(Vector3 from, Vector3 to) => Vector3.DistanceSquared(from, to) < ShortWay * ShortWay;

    /// <summary>Missile models fly along their +X axis</summary>
    public static Matrix Placement(Vector3 from, Vector3 to, float progress, float arcHeight, float scale)
    {
        progress = Math.Clamp(progress, 0, 1);
        var way = to - from;
        var position = from + way * progress;
        position.Z += 4 * arcHeight * progress * (1 - progress);
        float climb = way.Z + 4 * arcHeight * (1 - 2 * progress);
        float yaw = MathF.Atan2(way.Y, way.X);
        float pitch = MathF.Atan2(climb, MathF.Sqrt(way.X * way.X + way.Y * way.Y));
        return Matrix.CreateScale(scale) * Matrix.CreateRotationY(-pitch) * Matrix.CreateRotationZ(yaw) * Matrix.CreateTranslation(position);
    }
}
