using Hexa.NET.ImGui;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Utils;

namespace TheEngine.Inspectors;

public class BloomInspector : IRefInspectorDrawer<Bloom>
{
    public void Draw(Entity entity, ref Bloom component)
    {
        ImGui.Checkbox("Enabled"u8, ref component.Enabled);
        ImGui.SliderFloat("Threshold"u8, ref component.Threshold, 0, 4);
        ImGui.SliderFloat("Softness"u8, ref component.Softness, 0, 1);
        ImGui.SliderFloat("Intensity"u8, ref component.Intensity, 0, 2);
        ImGui.SliderFloat("Spread"u8, ref component.Spread, 0, 1);
    }
}

public class ToneMappingInspector : IRefInspectorDrawer<ToneMapping>
{
    public void Draw(Entity entity, ref ToneMapping component)
    {
        ImGui.Checkbox("Enabled"u8, ref component.Enabled);
        ImGui.SliderFloat("Exposure"u8, ref component.Exposure, 0.1f, 4);
        ImGui.SliderFloat("Compression start"u8, ref component.CompressionStart, 0.1f, 0.99f);
        ImGui.SliderFloat("Desaturation"u8, ref component.Desaturation, 0, 1);
    }
}
