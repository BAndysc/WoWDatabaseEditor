using TheMaths;

namespace TheEngine.Managers;

/// <summary>Where a label of the world is on the screen: the same sums as the shader of the labels does.</summary>
public static class WorldLabelMath
{
    /// <summary>The rectangle of a text, as parts of the view (0 - 1, y goes down). False when its place is behind the camera.</summary>
    /// <param name="view">of the camera</param>
    /// <param name="projection">of the camera</param>
    /// <param name="viewHeight">of the view in pixels</param>
    /// <param name="position">of the label in the world</param>
    /// <param name="size">of the text in yards</param>
    /// <param name="pivot">which point of the text is at the position</param>
    /// <param name="lift">how much higher the text is than its position</param>
    /// <param name="minPixelsPerYard">the label is not smaller than this on the screen, 0 = no limits</param>
    /// <param name="maxPixelsPerYard">nor bigger than this</param>
    public static bool TryGetRect(in Matrix view, in Matrix projection, float viewHeight, Vector3 position, Vector2 size,
        Vector2 pivot, float lift, float minPixelsPerYard, float maxPixelsPerYard, out Vector2 min, out Vector2 max)
    {
        min = max = default;
        var anchor = Vector4.Transform(new Vector4(position, 1), view);
        var clip = Vector4.Transform(anchor, projection);
        if (clip.W <= 0)
            return false;

        float scale = 1;
        if (minPixelsPerYard > 0)
        {
            float pixelsPerYard = MathF.Abs(projection.M22) * 0.5f * viewHeight / clip.W;
            scale = Math.Clamp(pixelsPerYard, minPixelsPerYard, maxPixelsPerYard) / pixelsPerYard;
        }

        // in the units of the label y goes down, in the view it goes up
        float left = -size.X * pivot.X;
        float top = -size.Y * pivot.Y - lift;
        var topLeft = ToView(anchor + new Vector4(left * scale, -top * scale, 0, 0), in projection);
        var bottomRight = ToView(anchor + new Vector4((left + size.X) * scale, -(top + size.Y) * scale, 0, 0), in projection);
        min = Vector2.Min(topLeft, bottomRight);
        max = Vector2.Max(topLeft, bottomRight);
        return true;
    }

    private static Vector2 ToView(Vector4 inViewSpace, in Matrix projection)
    {
        var clip = Vector4.Transform(inViewSpace, projection);
        return new Vector2(clip.X / clip.W * 0.5f + 0.5f, 0.5f - clip.Y / clip.W * 0.5f);
    }
}
