using System.Numerics;
using Hexa.NET.ImGui;
using Prism.Events;
using TheEngine;
using WDE.MapRenderer.Managers;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Phases;
using WDE.MapSpawns.Models.Solution;
using WDE.MapSpawns.Rendering.WorldPoints;
using WDE.MapSpawns.ViewModels;

namespace WDE.MapSpawns.Rendering.Phases;

/// <summary>The phase of the selected spawn in the inspector: who sees it, where the phase is given, changing it.</summary>
public class SpawnPhaseSection
{
    private const int MaxAreas = 6;
    private const string MaskPopup = "##setmask";
    private const int MaskColumns = 4;
    /// <summary>The bits of a mask are listed only when they fit in a line.</summary>
    private const int MaxListedBits = 4;

    private readonly ISpawnPhaseService phases;
    private readonly IGamePhaseService gamePhases;
    private readonly IWorldSpawnEditService editService;
    private readonly IGameContext gameContext;
    private readonly IEventAggregator eventAggregator;
    private readonly PhaseList list;
    private readonly SpawnInstance[] single = new SpawnInstance[1];

    public SpawnPhaseSection(ISpawnPhaseService phases,
        IGamePhaseService gamePhases,
        IWorldSpawnEditService editService,
        IGameContext gameContext,
        IEventAggregator eventAggregator)
    {
        this.phases = phases;
        this.gamePhases = gamePhases;
        this.editService = editService;
        this.gameContext = gameContext;
        this.eventAggregator = eventAggregator;
        list = new PhaseList(phases, gamePhases, gameContext);
    }

    public void Draw(SpawnInstance spawn)
    {
        if (!phases.IsAvailable)
            return;

        ImGui.SeparatorText("Phase"u8);
        var phase = spawn.Phase;
        if (phases.IsMask)
            DrawMask(spawn, phase);
        else
            DrawIds(spawn, phase);

        if (spawn.HasPendingPhase)
            ImGui.TextColored(EditorTheme.Warning, "Changed, not saved yet"u8);
        if (!spawn.IsVisibleInPhase(gamePhases))
            EditorWidgets.WrappedWarning(phases.GhostOthers ? "See-through: its phase is not shown now." : "Hidden: its phase is not shown now.");
    }

    private void DrawMask(SpawnInstance spawn, SpawnPhase phase)
    {
        if (phases.IsDefault(phase))
            ImGuiEx.TextDisabled($"Mask {phase.Mask}, the normal phase");
        else if (BitOperations.PopCount(phase.Mask) is > 1 and <= MaxListedBits)
            ImGuiEx.TextDisabled($"Mask {phase.Mask} ({string.Join(" + ", phases.PhasesOf(phase))})");
        else
            ImGuiEx.TextDisabled($"Mask {phase.Mask}");
        if (editService.IsAvailable)
        {
            if (ImGui.SmallButton("Change..."u8))
                ImGui.OpenPopup(MaskPopup);
            ImGui.SameLine();
        }
        if (ImGui.SmallButton("Show only this"u8))
            phases.ShowOnly(phases.PhasesOf(phase));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The 3D view shows only the spawns of this phase"u8);
        DrawMaskPopup(spawn, phase);
    }

    /// <summary>All 32 bits: too many for the panel, and hardly any spawn needs more than one.</summary>
    private void DrawMaskPopup(SpawnInstance spawn, SpawnPhase phase)
    {
        if (!ImGuiEx.BeginPopup(MaskPopup))
            return;
        ImGui.TextDisabled("Seen by everybody who has one of these phases"u8);
        if (ImGui.BeginTable("##bits"u8, MaskColumns, ImGuiTableFlags.SizingFixedFit))
        {
            foreach (var known in gamePhases.Phases)
            {
                var bit = known.Entry;
                bool on = (phase.Mask & bit) != 0;
                ImGui.TableNextColumn();
                // a spawn without any phase is never seen
                if (ImGui.Checkbox($"{bit}##bit{bit}", ref on) && (phase.Mask ^ bit) != 0)
                    Set(spawn, phase with { Mask = phase.Mask ^ bit }, "Change phase mask");
            }
            ImGui.EndTable();
        }
        ImGui.EndPopup();
    }

    private void DrawIds(SpawnInstance spawn, SpawnPhase phase)
    {
        if (phases.IsDefault(phase))
            ImGui.TextWrapped("Default phase: seen by everybody without another phase."u8);
        else if (phase.PhaseId != 0)
            ImGui.TextWrapped(phases.NameOf((uint)phase.PhaseId));
        else
        {
            var members = phases.PhasesOf(phase);
            ImGui.TextWrapped($"Phase group {phase.PhaseGroup}: seen in any of its {members.Count} phases");
            foreach (var member in members)
                ImGui.BulletText(phases.NameOf(member));
        }

        if (editService.IsAvailable)
        {
            if (ImGui.SmallButton(phases.IsDefault(phase) ? "Set phase..." : "Change..."))
            {
                list.Refresh(true);
                ImGui.OpenPopup("##setphase"u8);
            }
            if (!phases.IsDefault(phase))
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Remove"u8))
                    Set(spawn, phases.Default, "Remove from phase");
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Back to the default phase"u8);
            }
            ImGui.SameLine();
        }
        if (ImGui.SmallButton("Show only this"u8))
            phases.ShowOnly(phases.PhasesOf(phase));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The 3D view shows only the spawns of this phase"u8);

        DrawPicker(spawn);

        foreach (var member in phases.PhasesOf(phase))
            DrawAreas(member);
    }

    private void DrawPicker(SpawnInstance spawn)
    {
        if (!ImGuiEx.BeginPopup("##setphase"))
            return;
        ImGui.TextDisabled("Phases around the camera first"u8);
        list.Draw(480, 320, ImGui.GetTextLineHeightWithSpacing(), (phase, text) =>
        {
            if (ImGui.Selectable(text))
            {
                Set(spawn, phases.Of(phase), "Change phase");
                ImGui.CloseCurrentPopup();
            }
        });
        ImGui.EndPopup();
    }

    public void DrawAreas(uint phase)
    {
        if (!phases.HasPhaseAreas)
            return;
        if (phases.AreasOf(phase) is not { } areas)
        {
            ImGui.TextDisabled("Given in: ..."u8);
            return;
        }
        if (areas.Areas.Count == 0)
        {
            ImGui.TextDisabled("Given in no area (phase_area)."u8);
            return;
        }

        ImGuiEx.TextDisabled($"Phase {phase} is given in{(areas.Conditions > 0 ? $" ({areas.Conditions} conditions)" : "")}:");
        for (int i = 0; i < Math.Min(areas.Areas.Count, MaxAreas); i++)
        {
            var area = areas.Areas[i];
            ImGui.PushStyleColor(ImGuiCol.Text, EditorTheme.LinkText);
            bool open = ImGui.Selectable($"{Lucide.MapPin} {WorldPointNames.AreaName(gameContext.DbcManager, area)} ({area})##area{phase}_{area}");
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Opens the phase_area editor of this area"u8);
            if (open)
            {
                phases.ForgetAreas();
                eventAggregator.GetEvent<OpenPhaseAreaEditorEvent>().Publish(area);
            }
        }
        if (areas.Areas.Count > MaxAreas)
            ImGuiEx.TextDisabled($"and {areas.Areas.Count - MaxAreas} more");
    }

    private void Set(SpawnInstance spawn, SpawnPhase phase, string description)
    {
        single[0] = spawn;
        phases.SetPhase(single, phase, description);
    }
}
