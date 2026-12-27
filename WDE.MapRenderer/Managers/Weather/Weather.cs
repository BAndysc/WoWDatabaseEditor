using Hexa.NET.ImGui;
using TheEngine;
using TheEngine.ECS;
using TheEngine.Utils;
using TheMaths;
using WDE.MpqReader.DBC;

namespace WDE.MapRenderer.Managers.Weather;

/// <summary>What falls from the sky (or flies with the wind) around the camera now.</summary>
public struct Weather : IComponentData
{
    public WeatherKind Kind;
    /// <summary>How much of it there is now, 0 - 1. It goes little by little to what it is told to be.</summary>
    public float Amount;
    public Vector3 Color;
    /// <summary>How much of the light of a storm comes with it, 0 - 1</summary>
    public float StormLight;
    /// <summary>Yards per second, along x and y</summary>
    public Vector2 Wind;
}

public class WeatherInspector : IRefInspectorDrawer<Weather>
{
    public void Draw(Entity entity, ref Weather weather)
    {
        ImGuiEx.Text($"{weather.Kind}");
        ImGuiEx.Text($"Amount: {weather.Amount:0.00}");
        ImGui.ColorEdit3("Color", ref weather.Color);
        ImGui.SliderFloat("Wind along x"u8, ref weather.Wind.X, -5, 5);
        ImGui.SliderFloat("Wind along y"u8, ref weather.Wind.Y, -5, 5);
    }
}
