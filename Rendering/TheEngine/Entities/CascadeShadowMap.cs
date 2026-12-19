using TheEngine.ECS;

namespace TheEngine.Entities;

/// <summary>
/// Directional shadow configuration as an ECS component. The engine renders cascaded shadow maps
/// for the primary directional light <b>only while at least one enabled CascadeShadowMap entity
/// exists</b> - there is no global shadow toggle. Removing/disabling the component disables shadows;
/// all shadow tunables (cascade distances, resolution, biases) live here and are editable in the
/// entity inspector. See <see cref="Managers.CascadedShadowMapManager"/> and the shadow block in
/// SceneBuffer.cs / theengine.cginc.
/// </summary>
public struct CascadeShadowMap : IComponentData
{
    /// <summary>When true the entity is ignored, exactly as if the component weren't present.</summary>
    public bool Disabled;

    // Far bound of each cascade as a positive distance from the camera (view-space). Must be
    // ascending; cascade i covers [previous split (camera near for i=0), Split_i]. Split3 is the
    // overall shadow distance - geometry past it isn't shadowed and casters past it aren't collected.
    public float Split0;
    public float Split1;
    public float Split2;
    public float Split3;

    /// <summary>How far the light frustum is extruded back along the light direction so casters
    /// between the light and the cascade slice are still captured (world units).</summary>
    public float CasterExtrusion;

    /// <summary>Smallest caster each cascade draws, in that cascade's shadow-map texels (bounding radius).
    /// A caster smaller than a few texels would leave a shadow of a few flickering texels, so the far,
    /// coarse cascades only draw big objects (terrain, buildings, trees) - which lets the shadow distance
    /// reach far without paying for every small prop out there. 0 = every caster in every cascade.</summary>
    public float CasterMinTexels;

    /// <summary>Square depth-map resolution per cascade (texels). Changing it recreates the
    /// cascade textures, so prefer power-of-two values (1024 / 2048 / 4096).</summary>
    public int Resolution;

    /// <summary>Hardware depth bias applied while rendering the cascade depth (vkCmdSetDepthBias):
    /// constant factor and slope-scaled factor. Pushes stored depth away from the light to reduce
    /// self-shadowing acne.</summary>
    public float DepthBiasConstant;
    public float DepthBiasSlope;

    /// <summary>Shader-side sampling biases. NormalBias pushes the sample point out along the
    /// surface normal (scaled up at grazing angles) to keep acne off lit faces; ConstantBias is a
    /// flat depth-compare epsilon in WORLD units along the light (converted per cascade in the
    /// shader, so it doesn't scale with the fitted depth range). Shadows thinner than it vanish.</summary>
    public float NormalBias;
    public float ConstantBias;

    /// <summary>PCF blur. PcfRadius is the kernel half-size (taps = (2r+1)^2; 0 = hard shadows,
    /// higher = smoother but costlier). Blur scales the per-tap spacing in texels (wider penumbra).</summary>
    public int PcfRadius;
    public float Blur;

    /// <summary>Cross-fade band between adjacent cascades, as a fraction (0..0.5) of each cascade's
    /// range. 0 = a hard seam where the resolution changes; higher = the seam smoothly dissolves into
    /// the next cascade (costs a second PCF lookup only for fragments inside the band).</summary>
    public float CascadeBlend;

    /// <summary>Sensible default shadow settings.</summary>
    public static CascadeShadowMap CreateDefault() => new()
    {
        Disabled = false,
        Split0 = 20f,
        Split1 = 70f,
        Split2 = 250f,
        Split3 = 800f,
        CasterExtrusion = 120f,
        CasterMinTexels = 2.5f,
        Resolution = 2048,
        DepthBiasConstant = 1.5f,
        DepthBiasSlope = 3.0f,
        NormalBias = 0.08f,
        ConstantBias = 0.2f, // world units (see field doc); ~the old 0.0015 NDC at the old cascade-0 depth range
        PcfRadius = 1,
        Blur = 1.0f,
        CascadeBlend = 0.1f,
    };
}
