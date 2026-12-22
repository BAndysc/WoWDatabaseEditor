using TheEngine.ECS;

namespace TheEngine.Entities;

/// <summary>Very bright things glow. Works while at least one enabled entity with it exists, only in the game view.</summary>
public struct Bloom : IComponentData
{
    public bool Enabled = true;
    /// <summary>What is brighter glows, 1 = white.</summary>
    public float Threshold = 1.2f;
    /// <summary>How gradually the glow starts around the threshold.</summary>
    public float Softness = 0.2f;
    public float Intensity = 0.25f;
    /// <summary>0 = a thin glow, 1 = a wide one.</summary>
    public float Spread = 0.6f;

    public Bloom()
    {
    }
}
