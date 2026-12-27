namespace WDE.MapRenderer.Managers;

/// <summary>How the textures of a building are put together, see wmo.frag</summary>
public enum WmoPixelShader
{
    Diffuse = 0,
    Specular = 1,
    Metal = 2,
    Env = 3,
    Opaque = 4,
    EnvMetal = 5,
    TwoLayerDiffuse = 6,
    TwoLayerEnvMetal = 7,
    TwoLayerTerrain = 8,
    DiffuseEmissive = 9,
    MaskedEnvMetal = 10,
    EnvMetalEmissive = 11,
    TwoLayerDiffuseOpaque = 12,
    TwoLayerDiffuseEmissive = 13,
    AdditiveMaskedEnvMetal = 14,
    TwoLayerDiffuseMod2x = 15,
    TwoLayerDiffuseMod2xNA = 16,
    TwoLayerDiffuseAlpha = 17,
    /// <summary>Four layers which the vertices and the heights of the layers mix</summary>
    Layers = 18
}

/// <summary>Where the coordinates of the textures come from, see wmo.vert</summary>
public enum WmoVertexShader
{
    /// <summary>Both sets as they are in the model</summary>
    Plain = 0,
    /// <summary>The second texture is a reflection</summary>
    Reflection = 1,
    /// <summary>The second texture is a reflection, the third one uses the second set</summary>
    ReflectionAndSecondSet = 2,
    /// <summary>The second texture lies on the ground the same way everywhere</summary>
    Terrain = 3,
    /// <summary>The third texture is a reflection</summary>
    ThirdReflection = 4,
    /// <summary>Four sets of coordinates and a reflection in place of the usual third</summary>
    Layers = 5
}

public static class WmoShaders
{
    // by the shader number of the material
    private static readonly (WmoVertexShader Vertex, WmoPixelShader Pixel)[] Shaders =
    {
        (WmoVertexShader.Plain, WmoPixelShader.Diffuse),
        (WmoVertexShader.Plain, WmoPixelShader.Specular),
        (WmoVertexShader.Plain, WmoPixelShader.Metal),
        (WmoVertexShader.Reflection, WmoPixelShader.Env),
        (WmoVertexShader.Plain, WmoPixelShader.Opaque),
        (WmoVertexShader.Reflection, WmoPixelShader.EnvMetal),
        (WmoVertexShader.Plain, WmoPixelShader.TwoLayerDiffuse),
        (WmoVertexShader.ThirdReflection, WmoPixelShader.TwoLayerEnvMetal),
        (WmoVertexShader.Terrain, WmoPixelShader.TwoLayerTerrain),
        (WmoVertexShader.Plain, WmoPixelShader.DiffuseEmissive),
        (WmoVertexShader.Plain, WmoPixelShader.Diffuse), // a window to the water
        (WmoVertexShader.ReflectionAndSecondSet, WmoPixelShader.MaskedEnvMetal),
        (WmoVertexShader.ReflectionAndSecondSet, WmoPixelShader.EnvMetalEmissive),
        (WmoVertexShader.Plain, WmoPixelShader.TwoLayerDiffuseOpaque),
        (WmoVertexShader.Plain, WmoPixelShader.Diffuse), // a window of a submarine
        (WmoVertexShader.Plain, WmoPixelShader.TwoLayerDiffuseEmissive),
        (WmoVertexShader.Plain, WmoPixelShader.Diffuse), // terrain made of one texture
        (WmoVertexShader.ReflectionAndSecondSet, WmoPixelShader.AdditiveMaskedEnvMetal),
        (WmoVertexShader.Plain, WmoPixelShader.TwoLayerDiffuseMod2x),
        (WmoVertexShader.Plain, WmoPixelShader.TwoLayerDiffuseMod2xNA),
        (WmoVertexShader.Plain, WmoPixelShader.TwoLayerDiffuseAlpha),
        (WmoVertexShader.Plain, WmoPixelShader.Diffuse), // seen from far away
        (WmoVertexShader.Plain, WmoPixelShader.Diffuse), // layers with depth: the first one for now
        (WmoVertexShader.Layers, WmoPixelShader.Layers),
    };

    public static WmoPixelShader GetPixelShader(uint shader) => shader < Shaders.Length ? Shaders[shader].Pixel : WmoPixelShader.Diffuse;

    public static WmoVertexShader GetVertexShader(uint shader) => shader < Shaders.Length ? Shaders[shader].Vertex : WmoVertexShader.Plain;

    public static bool UsesThirdTexture(int pixelShader) => (WmoPixelShader)pixelShader is WmoPixelShader.TwoLayerEnvMetal or
        WmoPixelShader.MaskedEnvMetal or WmoPixelShader.EnvMetalEmissive or WmoPixelShader.AdditiveMaskedEnvMetal or
        WmoPixelShader.TwoLayerDiffuseMod2x or WmoPixelShader.TwoLayerDiffuseAlpha or WmoPixelShader.Layers;
}
