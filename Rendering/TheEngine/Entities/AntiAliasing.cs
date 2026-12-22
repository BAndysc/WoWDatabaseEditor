using TheEngine.ECS;

namespace TheEngine.Entities;

/// <summary>Smooths the jagged edges of the finished image. Works while at least one enabled entity
/// with it exists, only in the game view.</summary>
public struct AntiAliasing : IComponentData
{
    public bool Enabled = true;
    /// <summary>The contrast, relative to the brightness, from which something is an edge. Lower = more edges.</summary>
    public float EdgeThreshold = 0.125f;
    /// <summary>How much details thinner than a pixel are softened, 0 - 1.</summary>
    public float Subpixel = 0.6f;

    public AntiAliasing()
    {
    }
}
