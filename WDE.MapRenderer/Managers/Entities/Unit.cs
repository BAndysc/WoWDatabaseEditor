using Hexa.NET.ImGui;
using TheEngine.ECS;
using TheEngine.Utils;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>Creature or player: who it is.</summary>
public struct Unit : IComponentData
{
    public uint DisplayId;
    /// <summary>0 = a player, or a creature without a template</summary>
    public uint Entry;
    /// <summary>Size of the unit when it stands on its own</summary>
    public float BaseScale;
}

public sealed class UnitInspector : IRefInspectorDrawer<Unit>
{
    public void Draw(Entity entity, ref Unit unit)
    {
        ImGui.TextUnformatted(unit.Entry == 0 ? "No creature entry" : $"Entry: {unit.Entry}");
        ImGui.TextUnformatted($"Display id: {unit.DisplayId}");
        ImGui.TextUnformatted($"Scale: {unit.BaseScale}");
    }
}
