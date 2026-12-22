using TheEngine.ECS;
using TheMaths;
using WDE.MpqReader.DBC;

namespace WDE.MapRenderer.Managers.Sky;

/// <summary>The usual sky: a gradient with the sun, stars and clouds. Follows the light of the place the camera is in.</summary>
public struct Sky : IComponentData
{
    public Vector4 Top;
    public Vector4 Middle;
    public Vector4 TowardsHorizon;
    public Vector4 Horizon;
    public Vector4 JustAboveHorizon;
    public Vector4 Sun;
    public Vector4 Clouds;
    public float CloudsDensity;
    /// <summary>The colors stay as they are set here</summary>
    public bool ManualColors;
    /// <summary>The place doesn't choose the skyboxes, only <see cref="ManualSkybox"/> is shown</summary>
    public bool ManualSkyboxes;
    /// <summary>LightSkybox id, 0 = none</summary>
    public int ManualSkybox;
    /// <summary>A skybox is drawn instead of the gradient at the moment</summary>
    public bool IsCovered;

    internal void SetColors(BlendedLight light)
    {
        Top = light.GetColor(LightIntParamType.SkyTopMost);
        Middle = light.GetColor(LightIntParamType.SkyMiddle);
        TowardsHorizon = light.GetColor(LightIntParamType.SkyToHorizon);
        Horizon = light.GetColor(LightIntParamType.SkyHorizon);
        JustAboveHorizon = light.GetColor(LightIntParamType.SkyJustAboveHorizon);
        Sun = light.GetColor(LightIntParamType.SunColor);
        Clouds = light.GetColor(LightIntParamType.Clouds1);
        CloudsDensity = light.GetFloat(LightFloatParamType.CloudDensity);
    }
}

/// <summary>One model of the sky. It is animated like any other model and always stays around the camera.</summary>
public sealed class Skybox : IManagedComponentData
{
    public readonly LightSkybox Definition;
    internal readonly MdxManager.MdxInstance Model;
    internal readonly SkyboxBatch[] Batches;

    /// <summary>Opacity which the place gives it</summary>
    public float Weight;
    /// <summary>Opacity set by hand, instead of <see cref="Weight"/></summary>
    public float? ManualWeight;
    /// <summary>The usual sky is visible behind it</summary>
    public bool CombineWithSky;
    /// <summary>The animation follows the time of the day</summary>
    public bool FullDayAnimation;

    public float Opacity => ManualWeight ?? Weight;
    internal float UnusedTime;

    internal Skybox(LightSkybox definition, MdxManager.MdxInstance model, SkyboxBatch[] batches)
    {
        Definition = definition;
        Model = model;
        Batches = batches;
        CombineWithSky = (definition.Flags & LightSkyboxFlags.CombineWithSky) != 0;
        FullDayAnimation = (definition.Flags & LightSkyboxFlags.FullDayAnimation) != 0;
    }
}
