using Hexa.NET.ImGui;
using TheEngine;
using WDE.MapRenderer.Managers;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Phases;

namespace WDE.MapSpawns.Rendering.Phases;

/// <summary>Which phases the 3D view shows, and the phase new spawns get.</summary>
public class PhasesPopup
{
    private readonly ISpawnPhaseService phases;
    private readonly IGamePhaseService gamePhases;
    private readonly PlayerPhaseSection playerSection;
    private readonly PhaseList list;
    private string label = "Phases";
    private (int active, uint? working) labelFor = (-1, null);

    public PhasesPopup(ISpawnPhaseService phases, IGamePhaseService gamePhases, IGameContext gameContext, PlayerPhaseSection playerSection)
    {
        this.playerSection = playerSection;
        this.phases = phases;
        this.gamePhases = gamePhases;
        list = new PhaseList(phases, gamePhases, gameContext);
    }

    /// <summary>The button in the current row, nothing when the core has no phases.</summary>
    public void DrawButton()
    {
        if (!phases.IsAvailable)
            return;

        var state = (gamePhases.ActivePhases.Count, phases.WorkingPhase);
        if (state != labelFor)
        {
            labelFor = state;
            label = "Phases" + (state.Count > 0 ? $" ({state.Count})" : "") + (state.WorkingPhase is { } working ? $", new: {working}" : "");
        }

        ImGui.SameLine();
        // at the panel's default width the row ended in a clipped "Ph": wrap instead
        float buttonWidth = ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2;
        if (ImGui.GetContentRegionAvail().X < buttonWidth)
            ImGui.NewLine();
        if (ImGui.Button($"{label}###phases"))
        {
            list.Refresh(true);
            ImGui.OpenPopup("##phasespopup"u8);
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Which phases the 3D view shows and which one new spawns get"u8);

        if (!ImGuiEx.BeginPopup("##phasespopup"))
            return;

        ImGui.TextUnformatted("Spawns of other phases:"u8);
        ImGui.SameLine();
        if (ImGui.RadioButton("hidden"u8, !phases.GhostOthers))
            phases.GhostOthers = false;
        ImGui.SameLine();
        if (ImGui.RadioButton("see-through"u8, phases.GhostOthers))
            phases.GhostOthers = true;

        if (phases.WorkingPhase is { } current)
        {
            ImGui.TextColored(EditorTheme.SelectionGold, $"New spawns get: {phases.NameOf(current)}");
            ImGui.SameLine();
            if (ImGui.SmallButton("Stop"u8))
                phases.WorkingPhase = null;
        }
        else
            ImGui.TextDisabled("New spawns get the default phase."u8);

        ImGui.BeginDisabled(gamePhases.ActivePhases.Count == 0);
        if (ImGui.SmallButton(phases.IsMask ? "Show only the normal phase"u8 : "Show only the default phase"u8))
            phases.ShowOnly(phases.IsMask ? phases.PhasesOf(phases.Default) : Array.Empty<uint>());
        ImGui.EndDisabled();

        playerSection.DrawToggle();

        ImGui.Separator();
        list.Draw(560, 380, ImGui.GetFrameHeightWithSpacing(), DrawRow);
        ImGui.EndPopup();
    }

    private void DrawRow(uint phase, string text)
    {
        bool shown = phases.IsShown(phase);
        if (ImGui.Checkbox("##shown"u8, ref shown))
            phases.Show(phase, shown);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Show the spawns of this phase"u8);
        ImGui.SameLine();
        if (ImGui.Button("Only"u8))
            phases.ShowOnly(new[] { phase });
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Show only this phase"u8);
        ImGui.SameLine();
        bool working = phases.WorkingPhase == phase;
        if (working)
            EditorTheme.PushArmedButton();
        if (ImGui.Button("Use for new"u8))
            phases.WorkingPhase = working ? null : phase;
        if (working)
            EditorTheme.PopButtonColors();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("New and duplicated spawns get this phase"u8);
        ImGui.SameLine();
        ImGui.AlignTextToFramePadding();
        ImGui.TextUnformatted(text);
    }
}
