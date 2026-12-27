using Hexa.NET.ImGui;
using TheEngine;
using WDE.MapRenderer.Managers;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Phases;

namespace WDE.MapSpawns.Rendering.Phases;

/// <summary>A searchable list of phases: the ones of the loaded map with the number of spawns, then all others.</summary>
public class PhaseList
{
    private readonly ISpawnPhaseService phases;
    private readonly IGamePhaseService gamePhases;
    private readonly List<(uint phase, string text)> rows = new();
    private string filter = "";
    private string? builtFor;

    private readonly IGameContext gameContext;

    public PhaseList(ISpawnPhaseService phases, IGamePhaseService gamePhases, IGameContext gameContext)
    {
        this.gameContext = gameContext;
        this.phases = phases;
        this.gamePhases = gamePhases;
    }

    /// <summary>Counts the spawns again.</summary>
    public void Refresh(bool clearFilter)
    {
        if (clearFilter)
            filter = "";
        builtFor = null;
    }

    private void Build()
    {
        if (builtFor == filter)
            return;
        builtFor = filter;
        rows.Clear();
        var used = phases.CountOnMap(gameContext.CameraManager.Position);
        foreach (var (phase, count, nearby) in used)
            Add(phase, $"{phases.NameOf(phase)}  ({(nearby > 0 ? $"{nearby} nearby, " : "")}{count} on this map)");
        var onMap = used.Select(u => u.Phase).ToHashSet();
        foreach (var phase in gamePhases.GetAllPhases())
        {
            if (!onMap.Contains(phase.Entry))
                Add(phase.Entry, phase.DisplayLabel);
        }

        void Add(uint phase, string text)
        {
            if (filter.Length == 0 || text.Contains(filter, StringComparison.OrdinalIgnoreCase))
                rows.Add((phase, text));
        }
    }

    /// <summary>Draws the search box and the rows, the callback draws one row.</summary>
    public void Draw(float width, float height, float rowHeight, Action<uint, string> drawRow)
    {
        ImGui.SetNextItemWidth(width > 0 ? width : -1);
        ImGui.InputTextWithHint("##phasefilter"u8, "search by id or name..."u8, ref filter, 64);
        Build();
        if (ImGui.BeginChild("##phaselist"u8, new Vector2(width, height), ImGuiChildFlags.Borders))
        {
            if (rows.Count == 0)
                ImGui.TextDisabled("No phase like this."u8);
            var clipper = new ImGuiListClipper();
            clipper.Begin(rows.Count, rowHeight);
            while (clipper.Step())
            {
                for (int i = clipper.DisplayStart; i < clipper.DisplayEnd && i < rows.Count; i++)
                {
                    ImGui.PushID(i);
                    drawRow(rows[i].phase, rows[i].text);
                    ImGui.PopID();
                }
            }
            clipper.End();
        }
        ImGui.EndChild();
    }
}
