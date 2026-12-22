using Hexa.NET.ImGui;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Utils;

namespace TheEngine.Inspectors;

public class AmbientOcclusionInspector : IRefInspectorDrawer<AmbientOcclusion>
{
    public void Draw(Entity entity, ref AmbientOcclusion component)
    {
        ImGui.Checkbox("Enabled"u8, ref component.Enabled);
        ImGui.SliderFloat("Radius"u8, ref component.Radius, 0.1f, 5);
        ImGui.SliderFloat("Intensity"u8, ref component.Intensity, 0, 4);
        ImGui.SliderFloat("Fade distance"u8, ref component.FadeDistance, 10, 1000);
    }
}
