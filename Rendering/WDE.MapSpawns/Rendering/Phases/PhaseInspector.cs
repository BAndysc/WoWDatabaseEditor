using Hexa.NET.ImGui;
using TheEngine;
using WDE.MapRenderer.Managers;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Phases;

namespace WDE.MapSpawns.Rendering.Phases;

/// <summary>The panel of the Phases tool.</summary>
public sealed class PhaseInspector : IInspectorSection
{
    private readonly PhaseEditorModule module;
    private readonly ISpawnPhaseService phases;
    private readonly IWorldSpawnEditService editService;
    private readonly SpawnPhaseSection phaseSection;
    private readonly PlayerPhaseSection playerSection;
    private readonly PhaseList list;

    public PhaseInspector(PhaseEditorModule module, ISpawnPhaseService phases, IGamePhaseService gamePhases,
        IWorldSpawnEditService editService, IGameContext gameContext, SpawnPhaseSection phaseSection, PlayerPhaseSection playerSection)
    {
        this.module = module;
        this.phases = phases;
        this.editService = editService;
        this.phaseSection = phaseSection;
        this.playerSection = playerSection;
        list = new PhaseList(phases, gamePhases, gameContext);
    }

    public string Title => "Phases";
    public bool IsDirty => editService.IsAvailable && editService.HasChanges;
    public Func<Task>? SaveSelf => IsDirty ? Save : null;
    public bool SaveReportsItself => true;

    private Task Save()
    {
        editService.Save();
        return Task.CompletedTask;
    }

    public string? Hints => phases.BrushArmed
        ? "Drag: pick the spawns under the brush · Alt+drag: take them out · Esc: stop"
        : "Click: pick or unpick a spawn · Alt+click: edit the phase of a spawn · B: brush · H: show only the phase of the selected spawn";

    public void DrawContent()
    {
        DrawEditedPhase();
        DrawPicked();
        playerSection.Draw();
        DrawNearby();
        DrawView();
    }

    private void DrawEditedPhase()
    {
        ImGui.SeparatorText("Phase to edit"u8);
        if (phases.WorkingPhase is { } phase)
        {
            Swatch(phase);
            ImGui.TextWrapped(phases.NameOf(phase));
        }
        else
            EditorWidgets.WrappedHint("None. Choose one, or Alt+click a spawn to take its phase."u8);

        if (ImGui.SmallButton("Choose..."u8))
        {
            list.Refresh(true);
            ImGui.OpenPopup("##editphase"u8);
        }
        if (ImGuiEx.BeginPopup("##editphase"))
        {
            list.Draw(480, 320, ImGui.GetTextLineHeightWithSpacing(), (id, text) =>
            {
                if (ImGui.Selectable(text))
                {
                    phases.WorkingPhase = id;
                    ImGui.CloseCurrentPopup();
                }
            });
            ImGui.EndPopup();
        }

        if (phases.WorkingPhase is not { } chosen)
            return;
        ImGui.SameLine();
        if (ImGui.SmallButton("Show only this"u8))
            phases.ShowOnly(new[] { chosen });
        ImGui.SameLine();
        if (ImGui.SmallButton("Stop editing"u8))
            phases.WorkingPhase = null;
        else
            EditorWidgets.WrappedHint("New and duplicated spawns get this phase."u8);
        phaseSection.DrawAreas(chosen);
    }

    private void DrawPicked()
    {
        ImGui.SeparatorText("Picked spawns"u8);
        int count = module.Picked.Count;
        ImGui.TextUnformatted(count == 1 ? "1 spawn" : $"{count} spawns");
        ImGui.SameLine();
        ImGui.BeginDisabled(count == 0);
        if (ImGui.SmallButton("Clear"u8))
            module.ClearPicked();
        ImGui.EndDisabled();

        bool brush = phases.BrushArmed;
        if (ImGui.Checkbox("Brush"u8, ref brush))
            phases.BrushArmed = brush;
        if (brush)
        {
            ImGui.SameLine();
            ImGui.SetNextItemWidth(130);
            ImGui.SliderFloat("yards"u8, ref module.BrushRadius, 3, 60, "%.0f"u8);
        }
        ImGui.Checkbox("Creatures"u8, ref module.PickCreatures);
        ImGui.SameLine();
        ImGui.Checkbox("Gameobjects"u8, ref module.PickGameObjects);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("What the brush and \"Pick all\" take"u8);

        ImGui.BeginDisabled(!editService.IsAvailable || count == 0);
        if (phases.WorkingPhase is { } phase)
        {
            if (ImGui.Button($"Move to phase {phase}"))
                module.MovePicked(phases.Of(phase), $"Move {count} spawns to phase {phase}");
            ImGui.SameLine();
            if (ImGui.Button($"Copy to phase {phase}"))
                module.CopyPicked(phase);
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("New spawns at the same places, the picked ones stay"u8);
        }
        if (ImGui.Button("Move to the default phase"u8))
            module.MovePicked(phases.Default, $"Move {count} spawns to the default phase");
        ImGui.EndDisabled();

        if (phases.WorkingPhase is { } edited && ImGui.Button($"Pick all of phase {edited} on this map"))
            module.PickAllOf(edited);
    }

    private void DrawNearby()
    {
        ImGui.SeparatorText("Phases around here"u8);
        var nearby = module.Outlines.Nearby;
        if (nearby.Count == 0)
        {
            EditorWidgets.WrappedHint("Only spawns of the default phase."u8);
            return;
        }
        foreach (var (phase, _, count) in nearby)
        {
            ImGui.PushID((int)phase);
            Swatch(phase);
            ImGui.TextWrapped($"{phases.NameOf(phase)} ({count})");
            if (ImGui.SmallButton("Edit"u8))
                phases.WorkingPhase = phase;
            ImGui.SameLine();
            bool shown = phases.IsShown(phase);
            if (ImGui.SmallButton(shown ? "Hide"u8 : "Show"u8))
                phases.Show(phase, !shown);
            ImGui.SameLine();
            if (ImGui.SmallButton("Only"u8))
                phases.ShowOnly(new[] { phase });
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Show only the spawns of this phase"u8);
            ImGui.PopID();
        }
    }

    private void DrawView()
    {
        ImGui.SeparatorText("View"u8);
        bool outlines = module.Outlines.ShowOutlines;
        if (ImGui.Checkbox("Outline the phases around here"u8, ref outlines))
            module.Outlines.ShowOutlines = outlines;
        if (phases.HasPhaseAreas)
        {
            bool areas = module.Outlines.ShowAreas;
            if (ImGui.Checkbox("Border of the areas which give the phase"u8, ref areas))
                module.Outlines.ShowAreas = areas;
        }
        bool ghosts = phases.GhostOthers;
        if (ImGui.Checkbox("Other phases see-through"u8, ref ghosts))
            phases.GhostOthers = ghosts;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Otherwise the spawns of phases which are not shown are hidden"u8);
        if (ImGui.SmallButton(phases.IsMask ? "Show only the normal phase"u8 : "Show only the default phase"u8))
            phases.ShowOnly(phases.IsMask ? phases.PhasesOf(phases.Default) : Array.Empty<uint>());
    }

    private void Swatch(uint phase)
    {
        ImGui.ColorButton("##color"u8, module.Outlines.ColorOf(phase), ImGuiColorEditFlags.NoTooltip | ImGuiColorEditFlags.NoDragDrop,
            new Vector2(ImGui.GetTextLineHeight(), ImGui.GetTextLineHeight()));
        ImGui.SameLine();
    }
}
