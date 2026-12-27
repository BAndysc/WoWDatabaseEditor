namespace TheEngine.Entities;

public struct FogSettings
{
    public bool Enabled;
    public float Start;
    public float End;
    public Vector4 Color;

    /// <summary>More than 0 = the fog gets thicker with every yard by this part of what is still seen, instead of
    /// evenly from <see cref="Start"/> to <see cref="End"/>; past the end nothing is seen either way</summary>
    public float Density;
    /// <summary>The density above <see cref="Height"/></summary>
    public float HeightDensity;
    public float Height;
    /// <summary>1 / the height over which the lower fog becomes the upper one, 0 = there is only the lower one</summary>
    public float HeightScale;
    public Vector4 HeightColor;
    /// <summary>The color of the fog at <see cref="EndColorDistance"/> and farther</summary>
    public Vector4 EndColor;
    public float EndColorDistance;
}