using TheEngine.ECS;

namespace TheEngine.Entities;

/// <summary>Darkens corners, creases and places where things touch. Works while at least one enabled entity
/// with it exists, only in the game view.</summary>
public struct AmbientOcclusion : IComponentData
{
    public bool Enabled = true;
    /// <summary>How far, in yards, things darken each other.</summary>
    public float Radius = 1.5f;
    /// <summary>0 = none, 1 = as calculated, more = darker.</summary>
    public float Intensity = 1.3f;
    /// <summary>In yards, it fades out before it.</summary>
    public float FadeDistance = 250;

    public AmbientOcclusion()
    {
    }
}
