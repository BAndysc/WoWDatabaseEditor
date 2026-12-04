using Hexa.NET.ImGui;
using TheEngine;
using TheMaths;
using WDE.MapRenderer.Managers;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.AreaTriggers;
using WDE.MapSpawns.Rendering.WorldPoints;
using WDE.QueryGenerators.Generators.AreaTriggers;

namespace WDE.MapSpawns.Rendering.AreaTriggers;

/// <summary>
/// The Area-trigger tool's inspector: browse the DBC triggers of the current map, and for the
/// selected one edit its database side tables - teleport destination (with the per-expansion
/// requirement columns), tavern rest flag, exploration quest and script binding. The trigger
/// shapes themselves are client data and cannot be edited.
/// </summary>
public sealed class AreaTriggerInspector : IInspectorSection
{
    private readonly IAreaTriggerEditorService service;
    private readonly AreaTriggerEditorModule module;
    private readonly IGameContext gameContext;
    private readonly EntryPickerService entryPicker;

    private string filter = "";

    public AreaTriggerInspector(IAreaTriggerEditorService service, AreaTriggerEditorModule module,
        IGameContext gameContext, EntryPickerService entryPicker)
    {
        this.service = service;
        this.module = module;
        this.gameContext = gameContext;
        this.entryPicker = entryPicker;
    }

    public string Title => "Area triggers";

    public bool IsDirty => service.IsSupported && service.AnyDirty;

    public Func<Task>? SaveSelf => IsDirty ? service.Save : null;

    public Func<Task>? RevertSelf => IsDirty ? RevertAll : null;

    private Task RevertAll()
    {
        module.Reload();
        return Task.CompletedTask;
    }

    public string? Hints
    {
        get
        {
            if (!service.IsSupported)
                return "The current core has no areatrigger_teleport table";
            if (module.DragHint is { } dragHint)
                return dragHint;
            if (module.PlacementArmed)
                return "Click the world to place the teleport destination (on this map)";
            if (module.SelectedKey is { } selected && !service.Teleports.ContainsKey(selected))
                return "This trigger teleports nobody: place a destination in the panel · click another trigger to switch";
            if (module.SelectedKey != null)
                return "G grab destination · R rotate (landing facing) · Del: delete teleport · click another trigger to switch";
            return "Click a trigger shape to edit its teleport/tavern/quest data";
        }
    }

    public void DrawContent()
    {
        if (!service.IsSupported)
        {
            ImGui.TextDisabled("The current core has no\nareatrigger_teleport table."u8);
            return;
        }

        if (module.SelectedKey is { } key)
            DrawEditor(key);
        else
            DrawOverview();
    }

    private void DrawOverview()
    {
        ImGui.TextDisabled($"{module.Triggers.Count} triggers on this map");
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Trigger shapes come from AreaTrigger.dbc (client data)\nand cannot be added or moved - only their database\neffects (teleport, tavern, quest, script) are editable."u8);

        ImGui.SetNextItemWidth(-1);
        ImGui.InputTextWithHint("##filter"u8, "filter by id or name"u8, ref filter, 100);

        if (EditorWidgets.BeginList("##triggers"u8))
        {
            int shown = 0;
            foreach (var trigger in module.Triggers)
            {
                string label = module.DescribeTrigger(trigger.Id);
                if (filter.Length > 0 && !label.Contains(filter, StringComparison.OrdinalIgnoreCase))
                    continue;
                shown++;

                if (ImGui.Selectable(label))
                    module.SelectedKey = trigger.Id;
                if (ImGui.IsItemHovered())
                {
                    if (ImGui.IsMouseDoubleClicked(ImGuiMouseButton.Left))
                        module.FlyTo((uint)module.CurrentMapId, trigger.Position);
                    ImGui.SetTooltip("Click: edit · double-click: fly camera to it"u8);
                }
            }
            if (module.Triggers.Count == 0)
                ImGui.TextDisabled("No area triggers on this map."u8);
            else if (shown == 0)
                ImGui.TextDisabled($"No triggers match \"{filter}\"");
        }
        ImGui.EndChild();
    }

    private void DrawEditor(uint key)
    {
        if (EditorWidgets.BackRow("All triggers", "Back to the trigger list (a shape click reopens the editor)"))
        {
            module.SelectedKey = null;
            return;
        }

        ImGui.TextUnformatted(module.DescribeTrigger(key));
        if (module.TryGetTrigger(key, out var shape))
        {
            ImGui.TextDisabled(shape.IsBox
                ? $"Box {shape.BoxHalf.X * 2:0.#} × {shape.BoxHalf.Y * 2:0.#} × {shape.BoxHalf.Z * 2:0.#}"
                : $"Sphere, radius {shape.Radius:0.#}");
            if (EditorWidgets.FlyToButton("trigger"))
                module.FlyTo((uint)module.CurrentMapId, shape.Position);
        }
        else
        {
            EditorWidgets.WrappedHint("The trigger is on another map (its destination is here)."u8);
        }

        DrawTeleport(key);
        DrawTavern(key);
        DrawQuest(key);
        DrawScript(key);
    }

    private void DrawTeleport(uint key)
    {
        ImGui.SeparatorText("Teleport"u8);
        if (!service.Teleports.TryGetValue(key, out var row))
        {
            ImGui.TextDisabled("Entering this trigger teleports nobody."u8);
            if (module.PlacementArmed)
            {
                if (ImGui.Button($"{Lucide.X} Cancel placement"))
                    module.PlacementArmed = false;
            }
            else
            {
                if (ImGui.Button("Place destination (click world)"u8))
                    module.PlacementArmed = true;
                if (ImGui.IsItemHovered())
                    ImGui.SetTooltip("Then click the world where entering the trigger should teleport to"u8);
                ImGui.SameLine();
                if (ImGui.Button("Create at camera"u8))
                    module.CreateTeleportAtCamera(key);
            }
            return;
        }

        // drawn against a value COPY of the row, committed once below - the single UpdateTeleport
        // call gives the whole frame's edits one pre-change state on the undo stack (typing and
        // slider scrubs coalesce there per trigger)
        var fields = AreaTriggerTeleportFields.From(row);
        bool changed = false;

        string name = fields.Name ?? "";
        EditorWidgets.FitNextItem("Name"u8);
        if (ImGui.InputText("Name"u8, ref name, 127))
        {
            fields.Name = name;
            changed = true;
        }

        var dbc = gameContext.DbcManager;
        ImGui.TextDisabled($"Destination: {WorldPointNames.MapName(dbc, (int)fields.Map)}");

        int targetMap = (int)fields.Map;
        ImGui.SetNextItemWidth(90);
        if (ImGui.InputInt("Target map"u8, ref targetMap, 0, 0))
        {
            fields.Map = (uint)Math.Max(0, targetMap);
            changed = true;
        }

        var pos = new System.Numerics.Vector3(fields.Position.X, fields.Position.Y, fields.Position.Z);
        EditorWidgets.FitNextItem("Position"u8);
        if (ImGui.InputFloat3("Position", ref pos))
        {
            fields.Position = new Vector3(pos.X, pos.Y, pos.Z);
            changed = true;
        }

        float orientation = fields.Orientation;
        EditorWidgets.FitNextItem("Facing"u8);
        if (ImGui.SliderFloat("Facing"u8, ref orientation, 0f, MathF.Tau, "%.3f rad"u8))
        {
            fields.Orientation = orientation;
            changed = true;
        }
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip($"The teleported unit lands facing this way ({orientation * 180f / MathF.PI:0.#}°)\nCtrl+click to type an exact value");

        if (fields.Map == (uint)module.CurrentMapId)
        {
            if (ImGui.SmallButton($"{Lucide.ArrowDownToLine} Snap to ground"))
            {
                fields.Position = module.SnapToGround(fields.Position);
                changed = true;
            }
            ImGui.SameLine();
        }
        if (EditorWidgets.FlyToButton("destination"))
            module.FlyTo(fields.Map, fields.Position);
        ImGui.SameLine();
        if (module.PlacementArmed)
        {
            if (ImGui.SmallButton($"{Lucide.X} Cancel placement"))
                module.PlacementArmed = false;
        }
        else
        {
            if (ImGui.SmallButton("Move destination (click world)"u8))
                module.PlacementArmed = true;
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Click the world to move the destination there (always on the current map)"u8);
        }

        changed |= DrawRequirements(key, ref fields);

        ImGui.Separator();
        DrawDeleteTeleport(row);

        if (changed)
            service.UpdateTeleport(key, fields, AreaTriggerEditKind.TeleportFields);
    }

    private bool DrawRequirements(uint key, ref AreaTriggerTeleportFields fields)
    {
        var columns = service.TeleportColumns;
        bool changed = false;

        if ((columns & AreaTriggerTeleportColumns.Requirements) != 0)
        {
            ImGui.SeparatorText("Requirements"u8);

            int level = (int)fields.RequiredLevel;
            ImGui.SetNextItemWidth(90);
            if (ImGui.InputInt("Level"u8, ref level, 0, 0))
            {
                fields.RequiredLevel = (uint)Math.Max(0, level);
                changed = true;
            }

            changed |= DrawItemField("##req_item", "Item", key, ref fields,
                static (ref AreaTriggerTeleportFields f, uint v) => f.RequiredItem = v, fields.RequiredItem);
            changed |= DrawItemField("##req_item2", "Item 2", key, ref fields,
                static (ref AreaTriggerTeleportFields f, uint v) => f.RequiredItem2 = v, fields.RequiredItem2);
            changed |= DrawQuestField("##req_quest", "Quest done", key, ref fields,
                static (ref AreaTriggerTeleportFields f, uint v) => f.RequiredQuestDone = v, fields.RequiredQuestDone);
        }

        if ((columns & AreaTriggerTeleportColumns.HeroicRequirements) != 0)
        {
            changed |= DrawItemField("##heroic_key", "Heroic key", key, ref fields,
                static (ref AreaTriggerTeleportFields f, uint v) => f.HeroicKey = v, fields.HeroicKey);
            changed |= DrawItemField("##heroic_key2", "Heroic key 2", key, ref fields,
                static (ref AreaTriggerTeleportFields f, uint v) => f.HeroicKey2 = v, fields.HeroicKey2);
            changed |= DrawQuestField("##heroic_quest", "Heroic quest", key, ref fields,
                static (ref AreaTriggerTeleportFields f, uint v) => f.RequiredQuestDoneHeroic = v, fields.RequiredQuestDoneHeroic);
        }

        if ((columns & AreaTriggerTeleportColumns.ConditionId) != 0)
        {
            int condition = (int)fields.ConditionId;
            ImGui.SetNextItemWidth(90);
            if (ImGui.InputInt("Condition id"u8, ref condition, 0, 0))
            {
                fields.ConditionId = (uint)Math.Max(0, condition);
                changed = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("mangos_conditions entry checked on the entering player (0 = none)"u8);
        }

        if ((columns & AreaTriggerTeleportColumns.Status) != 0)
        {
            int status = (int)fields.Status;
            ImGui.SetNextItemWidth(90);
            if (ImGui.InputInt("Status"u8, ref status, 0, 0))
            {
                fields.Status = (uint)Math.Max(0, status);
                changed = true;
            }
        }

        if ((columns & AreaTriggerTeleportColumns.StatusFailedText) != 0)
        {
            string failedText = fields.StatusFailedText ?? "";
            EditorWidgets.FitNextItem("Failed text"u8);
            if (ImGui.InputText("Failed text"u8, ref failedText, 255))
            {
                fields.StatusFailedText = failedText;
                changed = true;
            }
            if (ImGui.IsItemHovered())
                ImGui.SetTooltip("Message shown to the player when the requirements are not met"u8);
        }

        return changed;
    }

    private delegate void TeleportFieldSetter(ref AreaTriggerTeleportFields fields, uint value);

    /// <summary>The async pickers return frames later, possibly after an undo/redo - commit by
    /// re-resolving the row by id instead of writing into a captured reference.</summary>
    private void CommitPicked(uint triggerId, TeleportFieldSetter setter, uint picked)
    {
        if (!service.Teleports.TryGetValue(triggerId, out var row))
            return;
        var fields = AreaTriggerTeleportFields.From(row);
        setter(ref fields, picked);
        service.UpdateTeleport(triggerId, fields, AreaTriggerEditKind.None);
    }

    private bool DrawItemField(string id, string label, uint key, ref AreaTriggerTeleportFields fields,
        TeleportFieldSetter setter, uint value)
    {
        bool changed = false;
        int v = (int)value;
        ImGui.SetNextItemWidth(90);
        if (ImGui.InputInt(label, ref v, 0, 0))
        {
            setter(ref fields, (uint)Math.Max(0, v));
            changed = true;
        }
        entryPicker.PickButton(id, "ItemParameter", "Pick an item from the list", (int)value,
            picked => CommitPicked(key, setter, (uint)Math.Max(0, picked)));
        return changed;
    }

    private bool DrawQuestField(string id, string label, uint key, ref AreaTriggerTeleportFields fields,
        TeleportFieldSetter setter, uint value)
    {
        bool changed = false;
        int v = (int)value;
        ImGui.SetNextItemWidth(90);
        if (ImGui.InputInt(label, ref v, 0, 0))
        {
            setter(ref fields, (uint)Math.Max(0, v));
            changed = true;
        }
        entryPicker.PickButton(id, "QuestParameter", "Pick a quest from the list", (int)value,
            picked => CommitPicked(key, setter, (uint)Math.Max(0, picked)));
        if (value > 0 && service.GetQuestName(value) is { } questName)
            ImGui.TextDisabled(questName);
        return changed;
    }

    private void DrawDeleteTeleport(AreaTriggerTeleportData row)
    {
        if (ImGui.Button($"{Lucide.Trash2} Delete teleport...", new System.Numerics.Vector2(-1, 0)))
            ImGui.OpenPopup("Delete areatrigger teleport"u8);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Deletes the areatrigger_teleport row. Applied on Save.\nThe trigger stops teleporting players!"u8);

        bool open = true;
        if (!ImGuiEx.BeginPopupModal("Delete areatrigger teleport", ref open, ImGuiWindowFlags.AlwaysAutoResize))
            return;

        ImGui.TextUnformatted($"Delete the teleport of areatrigger {row.Id}?");
        ImGui.TextDisabled("The database row is removed when you Save."u8);
        ImGui.Separator();
        if (ImGui.Button("Delete"u8, new System.Numerics.Vector2(120, 0)))
        {
            service.DeleteTeleport(row.Id);
            ImGui.CloseCurrentPopup();
        }
        ImGui.SameLine();
        if (ImGui.Button("Cancel"u8, new System.Numerics.Vector2(120, 0)))
            ImGui.CloseCurrentPopup();
        ImGui.EndPopup();
    }

    private void DrawTavern(uint key)
    {
        if (!service.SupportsTavern)
            return;

        ImGui.SeparatorText("Tavern"u8);
        bool isTavern = service.Taverns.TryGetValue(key, out var tavernName);
        if (ImGui.Checkbox("Rest area (tavern)"u8, ref isTavern))
            service.SetTavern(key, isTavern, isTavern ? tavernName ?? "" : null);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Players inside the trigger rest as if in an inn (areatrigger_tavern)"u8);

        if (isTavern && service.Taverns.ContainsKey(key))
        {
            string name = tavernName ?? "";
            EditorWidgets.FitNextItem("Tavern name"u8);
            if (ImGui.InputText("Tavern name"u8, ref name, 127))
                service.SetTavern(key, true, name);
        }
    }

    private void DrawQuest(uint key)
    {
        if (!service.SupportsQuestRelation)
            return;

        ImGui.SeparatorText("Exploration quest"u8);
        if (service.QuestRelations.TryGetValue(key, out var quest))
        {
            int q = (int)quest;
            ImGui.SetNextItemWidth(90);
            if (ImGui.InputInt("Quest"u8, ref q, 0, 0))
                service.SetQuestRelation(key, (uint)Math.Max(0, q));
            entryPicker.PickButton("##at_quest", "QuestParameter", "Pick a quest from the list", (int)quest,
                picked => service.SetQuestRelation(key, (uint)Math.Max(0, picked)));
            if (service.GetQuestName(quest) is { } questName)
                EditorWidgets.WrappedHint(questName);
            if (ImGui.SmallButton("Unlink quest"u8))
                service.SetQuestRelation(key, null);
        }
        else
        {
            ImGui.TextDisabled("Entering the trigger completes no quest."u8);
            entryPicker.PickButton("##at_quest_add", "QuestParameter",
                "Link a quest: entering the trigger completes its exploration objective\n(areatrigger_involvedrelation)", 0,
                picked =>
                {
                    if (picked > 0)
                        service.SetQuestRelation(key, (uint)picked);
                });
        }
    }

    private void DrawScript(uint key)
    {
        if (!service.SupportsScript)
            return;

        ImGui.SeparatorText("Script"u8);
        string script = service.ScriptNames.TryGetValue(key, out var s) ? s : "";
        EditorWidgets.FitNextItem("ScriptName"u8);
        if (ImGui.InputText("ScriptName"u8, ref script, 127))
            service.SetScriptName(key, script);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("scripted_areatrigger: the name must match a script in the core's\nscript library. Empty removes the row."u8);
    }
}
