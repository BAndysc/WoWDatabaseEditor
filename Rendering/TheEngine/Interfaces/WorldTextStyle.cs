using TheMaths;

namespace TheEngine.Interfaces;

/// <summary>How a text in the world looks like. Sizes are in yards at a distance from which the text is drawn in its
/// natural size: nearer or farther it stays readable, see <see cref="KeepsReadableSize"/>.</summary>
public struct WorldTextStyle
{
    public string Font = "droidsans";
    public float FontSize = 0.25f;
    /// <summary>Which point of the text is at its position, (0.5, 1) = the middle of the bottom</summary>
    public Vector2 Pivot = new(0.5f, 1);
    /// <summary>How much higher the text is than its position, to put a few texts one over another</summary>
    public float Lift;
    public float VisibilityDistance = 50;
    public Vector4 Color = Vector4.One;
    /// <summary>With no background: of the outline of letters</summary>
    public Vector4 BorderColor = new(0, 0, 0, 1);
    /// <summary>Transparent = no background</summary>
    public Vector4 BackgroundColor;
    /// <summary>The background is a speech bubble which points at the position</summary>
    public bool HasTail;
    /// <summary>Doesn't get smaller with the distance than what can be read nor covers the screen when it is near</summary>
    public bool KeepsReadableSize = true;
    /// <summary>Not visible when something is in front of its position</summary>
    public bool HiddenByWorld = true;

    public WorldTextStyle()
    {
    }
}
