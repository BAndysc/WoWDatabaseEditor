using TheEngine;
using Hexa.NET.ImGui;
using TheEngine.ECS;
using TheEngine.Utils;

namespace WDE.MapRenderer.Managers.Effects;

public sealed class SpellAreaInspector : IRefInspectorDrawer<SpellArea>
{
    public void Draw(Entity entity, ref SpellArea component)
    {
        ImGuiEx.Text($"Spell: {component.Spell}");
        ImGui.SliderFloat("Radius"u8, ref component.Radius, 0, 50);
        ImGui.TextUnformatted(component.IsNear ? "Shown"u8 : "Too far to be shown"u8);
    }
}
