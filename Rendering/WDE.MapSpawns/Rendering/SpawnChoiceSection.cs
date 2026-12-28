using Hexa.NET.ImGui;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.ViewModels;

namespace WDE.MapSpawns.Rendering;

/// <summary>The part of the inspector for spawns on which one of several creatures or objects appears.</summary>
public sealed class SpawnChoiceSection(ISpawnsContainer spawnsContainer)
{
    /// <summary>The spawn whose shown creature was changed: its instance has to be made again.</summary>
    public SpawnInstance? Draw(SpawnInstance spawn)
    {
        if (spawn.Candidates.Count == 0)
            return null;

        ImGui.SeparatorText("One of these appears here"u8);
        SpawnInstance? changed = null;
        foreach (var candidate in spawn.Candidates)
        {
            ImGui.PushID((int)candidate.Entry);
            if (ImGui.RadioButton($"{candidate.Name} ({candidate.Entry})", candidate.Entry == spawn.Entry) && candidate.Entry != spawn.Entry)
            {
                spawnsContainer.Choices?.Pick(SpawnDifferences.RefOf(spawn), candidate.Entry);
                changed = spawn;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Shows this one here. Only in the 3D view, the database stays as it is."u8);
            ImGui.PopID();
        }
        return changed;
    }
}
