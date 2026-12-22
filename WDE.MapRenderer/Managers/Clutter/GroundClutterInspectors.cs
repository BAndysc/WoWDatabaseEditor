using Hexa.NET.ImGui;
using TheEngine.ECS;
using TheEngine.Utils;

namespace WDE.MapRenderer.Managers.Clutter;

public sealed class GroundClutterInspector : IRefInspectorDrawer<GroundClutter>
{
    public void Draw(Entity entity, ref GroundClutter component)
    {
        ImGui.Checkbox("Enabled"u8, ref component.Enabled);
        ImGui.SliderFloat("Distance"u8, ref component.Distance, 10, 250);
        ImGui.SliderFloat("Density"u8, ref component.Density, 0, 4);
        ImGui.SliderFloat("Alpha test"u8, ref component.AlphaTest, 0, 1);
    }
}

public sealed class GroundClutterCellInspector : IRefInspectorDrawer<GroundClutterCell>
{
    public void Draw(Entity entity, ref GroundClutterCell component)
    {
        ImGui.TextUnformatted($"Tile: {component.TileX}, {component.TileZ}");
        ImGui.TextUnformatted($"Cell: {component.Row}, {component.Column}");
        ImGui.TextUnformatted($"Plants and stones: {component.Doodads}");
    }
}
