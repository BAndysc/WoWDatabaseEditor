using System;
using System.Numerics;
using System.Threading.Tasks;
using Hexa.NET.ImGui;
using TheEngine;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.CreatureLinking;

namespace WDE.MapSpawns.Rendering.CreatureLinking;

/// <summary>
/// The Creature-linking tool's inspector: pick the link mode (guid vs entry) and edit the selected
/// link's flags (+ search range for entry links). Links themselves are created/selected in the
/// world (drag one creature onto another; click an arrow). World interaction lives in
/// <see cref="CreatureLinkEditorModule"/>; state in <see cref="ICreatureLinkEditorService"/>.
/// </summary>
public sealed class CreatureLinkInspector : IInspectorSection
{
    private readonly ICreatureLinkEditorService service;

    public CreatureLinkInspector(ICreatureLinkEditorService service)
    {
        this.service = service;
    }

    public string Title => "Creature linking";

    public bool IsDirty => service.IsSupported && service.AnyDirty;

    public Func<Task>? SaveSelf => IsDirty ? service.Save : null;

    public Func<Task>? RevertSelf => IsDirty ? (() => service.LoadForMap(service.LoadedMap)) : null;

    public string? Hints
    {
        get
        {
            if (!service.IsSupported)
                return "The current core has no creature_linking table";
            if (service.Selected != null)
                return "Del: remove link · drag a creature onto another: link it as slave -> master";
            return service.Mode == CreatureLinkMode.Entry
                ? "By entry: drag a creature onto another to link their entries · click an arrow to select"
                : "By guid: drag a creature onto another to link them · click an arrow to select";
        }
    }

    public void DrawContent()
    {
        if (!service.IsSupported)
        {
            ImGui.TextDisabled("The current core has no\ncreature_linking table."u8);
            return;
        }

        DrawModePicker();
        ImGui.Separator();

        if (service.Selected != null &&
            EditorWidgets.BackRow("Deselect link", "Stop editing this link (it stays in the world)"))
        {
            service.Selected = null;
            return;
        }

        switch (service.Selected)
        {
            case EditableCreatureLink guidLink:
                DrawGuidLinkEditor(guidLink);
                break;
            case EditableCreatureLinkTemplate templateLink:
                DrawTemplateLinkEditor(templateLink);
                break;
            default:
                ImGui.TextDisabled("No link selected."u8);
                ImGui.TextDisabled("Drag a creature onto another to link it\n(slave -> master); click an arrow to edit."u8);
                break;
        }

        DecalLegend.Draw(
            (CreatureLinkRenderStage.GuidArrowColor, "guid link"),
            (CreatureLinkRenderStage.EntryArrowColor, "entry link"),
            (CreatureLinkRenderStage.SelectedColor, "selected"));
    }

    private void DrawModePicker()
    {
        ImGui.TextUnformatted("New link creates:"u8);
        if (ImGui.RadioButton("creature_linking (guid)"u8, service.Mode == CreatureLinkMode.Guid))
            service.Mode = CreatureLinkMode.Guid;
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Links one concrete slave spawn to one master spawn (by guid)"u8);

        ImGui.BeginDisabled(!service.SupportsTemplateLinks);
        if (ImGui.RadioButton("creature_linking_template (entry)"u8, service.Mode == CreatureLinkMode.Entry))
            service.Mode = CreatureLinkMode.Entry;
        ImGui.EndDisabled();
        if (ImGui.IsItemHovered(ImGuiHoveredFlags.AllowWhenDisabled))
            ImGui.SetTooltip(service.SupportsTemplateLinks
                ? "Links every spawn of the slave entry on this map to the master entry"u8
                : "The current core has no creature_linking_template table"u8);
    }

    // ------------------------------------------------------------------ selected editors ---------

    private void DrawGuidLinkEditor(EditableCreatureLink link)
    {
        ImGui.TextUnformatted($"slave {link.Guid}  {Lucide.ArrowRight}  master {link.MasterGuid}");
        // edits go through the service (not the row's own mutators) so they record undo steps
        if (DrawFlags(link.Flag, out var newFlag))
            service.SetLinkFlag(link, newFlag);
        DrawRemoveButton(() => service.RemoveGuidLink(link));
    }

    private void DrawTemplateLinkEditor(EditableCreatureLinkTemplate link)
    {
        ImGui.TextUnformatted($"entry {link.Entry} (map {link.Map})  {Lucide.ArrowRight}  master entry {link.MasterEntry}");

        int range = (int)link.SearchRange;
        ImGui.SetNextItemWidth(120);
        // per-keystroke edits: the service coalesces them into one undo step per link
        if (ImGui.InputInt("Search range"u8, ref range))
            service.SetLinkSearchRange(link, (uint)Math.Max(0, range));
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Range (from spawn coordinates) master and slave are paired within.\n0 = whole map (the master entry must have exactly one spawn)."u8);

        if (DrawFlags(link.Flag, out var newFlag))
            service.SetLinkFlag(link, newFlag);
        DrawRemoveButton(() => service.RemoveTemplateLink(link));
    }

    private static bool DrawFlags(uint flag, out uint newFlag)
    {
        newFlag = flag;
        int setCount = System.Numerics.BitOperations.PopCount(flag);
        if (!ImGui.CollapsingHeader($"Flags ({setCount} set)###linkflags"))
            return false;

        foreach (var (bit, name) in CreatureLinkFlags.All)
        {
            bool on = (flag & bit) != 0;
            if (ImGui.Checkbox($"{name}##flag{bit}", ref on))
            {
                if (on)
                    newFlag |= bit;
                else
                    newFlag &= ~bit;
            }
        }
        return newFlag != flag;
    }

    private static void DrawRemoveButton(Action remove)
    {
        EditorTheme.PushDestructiveButton();
        bool clicked = ImGui.SmallButton($"{Lucide.Trash2} Remove link");
        ImGui.PopStyleColor(3);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Remove this link.\nPending until Save - Revert restores it."u8);
        if (clicked)
            remove();
    }
}
