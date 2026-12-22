using TheEngine.ECS;

namespace TheEngine.Entities;

/// <summary>Colors brighter than the screen can show are squeezed into its range instead of being cut, so bright
/// places keep their details. Darker colors don't change. Works while at least one enabled entity with it exists,
/// only in the game view.</summary>
public struct ToneMapping : IComponentData
{
    public bool Enabled = true;
    public float Exposure = 1;
    /// <summary>Colors up to it don't change, 1 = white.</summary>
    public float CompressionStart = 0.8f;
    /// <summary>How quickly very bright colors turn white.</summary>
    public float Desaturation = 0.15f;

    public ToneMapping()
    {
    }
}
