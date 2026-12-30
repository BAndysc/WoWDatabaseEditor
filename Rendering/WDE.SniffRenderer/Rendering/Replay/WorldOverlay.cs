using Hexa.NET.ImGui;
using TheEngine.Interfaces;
using TheMaths;
using Vector2 = System.Numerics.Vector2;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Draws lines between places of the world over the view of one frame. They are not hidden by the ground or by
/// walls: who points at whom has to be seen.</summary>
public readonly ref struct WorldOverlay
{
    private const int ArcSteps = 24;
    private const int RingSteps = 28;
    // the middle of an arc is this part of its length higher than its ends
    private const float ArcRise = 0.12f;
    private const float MaxArcRise = 6;
    private const float ArrowLength = 13;
    private const float ArrowHalfWidth = 6;

    private readonly Matrix viewProjection;
    private readonly RectangleF view;
    private readonly ImDrawListPtr draw;

    public WorldOverlay(ICamera camera, RectangleF view, ImDrawListPtr draw)
    {
        viewProjection = camera.ViewMatrix * camera.ProjectionMatrix;
        this.view = view;
        this.draw = draw;
    }

    /// <summary>False when the place is behind the camera</summary>
    public bool TryProject(Vector3 place, out Vector2 point)
    {
        var clip = Vector4.Transform(new Vector4(place, 1), viewProjection);
        if (clip.W <= 0.01f)
        {
            point = default;
            return false;
        }
        point = new Vector2(view.X + (clip.X / clip.W * 0.5f + 0.5f) * view.Width, view.Y + (0.5f - clip.Y / clip.W * 0.5f) * view.Height);
        return true;
    }

    /// <param name="from">where it starts</param>
    /// <param name="to">where the arrow is</param>
    /// <param name="part">how much of the way is drawn, 0 - 1</param>
    /// <param name="color">of the line</param>
    /// <param name="thickness">in pixels</param>
    public void DrawArc(Vector3 from, Vector3 to, float part, Vector4 color, float thickness)
    {
        var rise = Math.Min(Vector3.Distance(from, to) * ArcRise, MaxArcRise);
        uint packed = ImGui.ColorConvertFloat4ToU32(color);
        uint shade = ImGui.ColorConvertFloat4ToU32(new System.Numerics.Vector4(0, 0, 0, color.W * 0.5f));
        Vector2 before = default, last = default;
        bool hasBefore = false;
        for (int i = 0; i <= ArcSteps; ++i)
        {
            float t = part * i / ArcSteps;
            var place = Vector3.Lerp(from, to, t);
            place.Z += rise * 4 * t * (1 - t);
            if (!TryProject(place, out var point))
            {
                hasBefore = false;
                continue;
            }
            if (hasBefore)
            {
                draw.AddLine(before, point, shade, thickness + 2);
                draw.AddLine(before, point, packed, thickness);
                last = before;
            }
            before = point;
            hasBefore = true;
        }
        if (!hasBefore || last == default)
            return;
        var way = before - last;
        if (way.LengthSquared() < 0.01f)
            return;
        way = Vector2.Normalize(way);
        var side = new Vector2(-way.Y, way.X) * ArrowHalfWidth;
        var tail = before - way * ArrowLength;
        draw.AddTriangleFilled(before + way * 2, tail + side, tail - side, packed);
    }

    /// <summary>A circle which lies flat around a place</summary>
    public void DrawRing(Vector3 center, float radius, Vector4 color, float thickness)
    {
        uint packed = ImGui.ColorConvertFloat4ToU32(color);
        Vector2 before = default;
        bool hasBefore = false;
        for (int i = 0; i <= RingSteps; ++i)
        {
            var (sin, cos) = MathF.SinCos(MathF.Tau * i / RingSteps);
            bool isSeen = TryProject(center + new Vector3(cos * radius, sin * radius, 0), out var point);
            if (isSeen && hasBefore)
                draw.AddLine(before, point, packed, thickness);
            before = point;
            hasBefore = isSeen;
        }
    }

    /// <summary>A text with its middle over a place</summary>
    public void DrawLabel(Vector3 place, string text, Vector4 color)
    {
        if (!TryProject(place, out var point))
            return;
        var size = ImGui.CalcTextSize(text);
        var at = point - new Vector2(size.X / 2, size.Y);
        var margin = new Vector2(5, 2);
        draw.AddRectFilled(at - margin, at + size + margin, ImGui.ColorConvertFloat4ToU32(new System.Numerics.Vector4(0.03f, 0.03f, 0.04f, 0.75f * color.W)), 3);
        draw.AddText(at, ImGui.ColorConvertFloat4ToU32(color), text);
    }
}
