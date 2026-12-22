using TheEngine.ECS;
using TheEngine.Interfaces;
using TheEngine.Utils;
using TheMaths;

namespace TheEngine.Entities;

public enum DecalBlend
{
    Alpha,
    /// <summary>Adds light, nothing is lit or darkened</summary>
    Add,
    Multiply,
    /// <summary>Gray changes nothing</summary>
    Multiply2X
}

public struct Decal : IComponentData
{
    public bool Disabled;
    public Vector4 Color;       // rgb tint, a = opacity multiplier
    public float FadeAngleCos;  // cosine threshold; surfaces more perpendicular to the decal's
                                 // projection axis than this fade to fully transparent
    public DecalBlend Blend;
    public bool Unlit;          // shown in its own color, no matter how dark the surface is
    public bool SkipModels;     // paints only the surfaces of the world, not the objects standing there
    public bool ClampU;         // the edge of the texture is stretched instead of repeating the texture
    public bool ClampV;
    // texture coordinate = dot(U, (x, y, 1)), where x and y are -1..1 in the box; both zero = the texture fills the box
    public Vector3 U;
    public Vector3 V;
    private StaticReference albedoGcHandle;

    public ITexture? Albedo
    {
        get => albedoGcHandle.IsEmpty ? null : (Static.TryGet(albedoGcHandle, out var value) ? (ITexture?)value : null);
        set
        {
            if (!albedoGcHandle.IsEmpty)
            {
                albedoGcHandle.Free();
                albedoGcHandle = default;
            }

            if (value != null)
                albedoGcHandle = value.GetStaticReference();
        }
    }

    // picked up automatically by ComponentTypeData<Decal> via naming convention
    public static void OnRemoved(Engine engine, Entity entity, ref Decal component)
    {
        component.Albedo = null;
    }
}
