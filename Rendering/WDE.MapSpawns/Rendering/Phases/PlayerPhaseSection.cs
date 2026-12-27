using Hexa.NET.ImGui;
using TheEngine;
using WDE.MapRenderer.Managers;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Phases;
using WDE.MapSpawns.Rendering.WorldPoints;
using WDE.QueryGenerators.Models;

namespace WDE.MapSpawns.Rendering.Phases;

/// <summary>"See as a player": the quests the phases of the area ask about, and the phases the player has with them.</summary>
public sealed class PlayerPhaseSection
{
    private const float MaxListHeight = 230;

    private static readonly PlayerQuestState[] States = Enum.GetValues<PlayerQuestState>();

    private readonly PlayerPhaseView view;
    private readonly ISpawnPhaseService phases;
    private readonly IGameContext gameContext;

    public PlayerPhaseSection(PlayerPhaseView view, ISpawnPhaseService phases, IGameContext gameContext)
    {
        this.view = view;
        this.phases = phases;
        this.gameContext = gameContext;
    }

    public void DrawToggle()
    {
        if (!view.IsAvailable)
            return;
        bool enabled = view.Enabled;
        if (ImGui.Checkbox("Show what a player sees here"u8, ref enabled))
            view.Enabled = enabled;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Shows the phases which the area of the camera gives to a player,\nyou choose the quests of this player in the Phases tool"u8);
    }

    public void Draw()
    {
        if (!view.IsAvailable)
            return;
        ImGui.SeparatorText("See as a player"u8);
        DrawToggle();
        if (!view.Enabled)
            return;

        if (view.Area == 0)
        {
            ImGui.TextDisabled(view.IsLoading ? "Loading..."u8 : "Unknown area"u8);
            return;
        }
        ImGui.TextWrapped($"{Lucide.MapPin} {WorldPointNames.AreaName(gameContext.DbcManager, view.Area)}");
        ImGui.SameLine();
        if (ImGui.SmallButton("Reload"u8))
            view.Reload();
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Reads the phases of the areas and their conditions again"u8);
        if (view.Phases.Count == 0)
        {
            EditorWidgets.WrappedHint("No phases are given here: everybody sees the same."u8);
            return;
        }

        // a city can have forty phases
        if (view.Quests.Count > 0 || view.Checks.Count > 0)
        {
            if (BeginList("##quests"u8))
            {
                DrawQuests();
                DrawChecks();
            }
            ImGui.EndChild();
        }
        ImGui.TextUnformatted("The player gets:"u8);
        if (BeginList("##phases"u8))
            DrawPhases();
        ImGui.EndChild();
        if (view.HidesDefault is { } phase)
            EditorWidgets.WrappedHint($"Spawns without a phase are hidden: phase {phase} is not a cosmetic one.");
    }

    /// <summary>As high as what is in it, up to a limit.</summary>
    private static bool BeginList(ReadOnlySpan<byte> id)
    {
        ImGui.SetNextWindowSizeConstraints(Vector2.Zero, new Vector2(float.MaxValue, MaxListHeight));
        return ImGui.BeginChild(id, Vector2.Zero, ImGuiChildFlags.AutoResizeY | ImGuiChildFlags.Borders);
    }

    private void DrawQuests()
    {
        // (a change makes the list again)
        for (int i = 0; i < view.Quests.Count; i++)
        {
            var quest = view.Quests[i];
            ImGui.PushID((int)quest);
            ImGui.TextWrapped(view.NameOfQuest(quest));
            var state = view.StateOf(quest);
            ImGui.SetNextItemWidth(130);
            if (ImGui.BeginCombo("##state"u8, PlayerPhaseView.NameOf(state)))
            {
                foreach (var other in States)
                {
                    if (ImGui.Selectable(PlayerPhaseView.NameOf(other), other == state))
                        view.SetQuest(quest, other);
                }
                ImGui.EndCombo();
            }
            if (i > 0)
            {
                ImGui.SameLine();
                if (ImGui.SmallButton("Quests above done"u8))
                    view.SetEarlierRewarded(quest);
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Sets all the quests above this one to rewarded"u8);
            }
            ImGui.PopID();
        }
        if (view.Quests.Count > 1 && ImGui.SmallButton("No quests taken"u8))
            view.ResetQuests();
    }

    private void DrawChecks()
    {
        for (int i = 0; i < view.Checks.Count; i++)
        {
            var check = view.Checks[i];
            bool value = view.IsTrue(check);
            ImGui.PushID(check.Key);
            if (ImGui.Checkbox("##check"u8, ref value))
                view.SetTrue(check, value);
            ImGui.SameLine();
            ImGui.TextWrapped(view.TextOf(check));
            ImGui.PopID();
        }
    }

    private void DrawPhases()
    {
        foreach (var (rule, active) in view.Phases)
        {
            ImGui.PushStyleColor(ImGuiCol.Text, active ? EditorTheme.SelectionGold : ImGui.GetStyle().Colors[(int)ImGuiCol.TextDisabled]);
            ImGui.TextWrapped($"{(active ? Lucide.Check : Lucide.X)} {phases.NameOf(rule.Phase)}");
            ImGui.PopStyleColor();
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip(view.Describe(rule.Conditions));
        }
    }
}
