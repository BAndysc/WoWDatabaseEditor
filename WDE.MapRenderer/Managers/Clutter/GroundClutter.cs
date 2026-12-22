using TheEngine.ECS;

namespace WDE.MapRenderer.Managers.Clutter;

/// <summary>Settings of the small plants and stones growing on the terrain around the camera.</summary>
public struct GroundClutter : IComponentData
{
    public bool Enabled = true;
    /// <summary>In yards, they fade out before it.</summary>
    public float Distance = 110;
    /// <summary>1 = as many as the terrain textures define.</summary>
    public float Density = 1;
    /// <summary>Pixels with less opacity are not drawn.</summary>
    public float AlphaTest = 0.4f;

    public GroundClutter()
    {
    }
}

/// <summary>Everything that grows on one of 16x16 parts of a terrain tile.</summary>
public struct GroundClutterCell : IComponentData
{
    public int TileX;
    public int TileZ;
    /// <summary>Along X</summary>
    public int Row;
    /// <summary>Along Y</summary>
    public int Column;
    public int Doodads;
}
