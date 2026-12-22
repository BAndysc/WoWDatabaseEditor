using Hexa.NET.ImGui;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Utils;

namespace TheEngine.Inspectors;

public class AntiAliasingInspector : IRefInspectorDrawer<AntiAliasing>
{
    public void Draw(Entity entity, ref AntiAliasing component)
    {
        ImGui.Checkbox("Enabled"u8, ref component.Enabled);
        ImGui.SliderFloat("Edge threshold"u8, ref component.EdgeThreshold, 0.03f, 0.5f);
        ImGui.SliderFloat("Subpixel"u8, ref component.Subpixel, 0, 1);
    }
}
