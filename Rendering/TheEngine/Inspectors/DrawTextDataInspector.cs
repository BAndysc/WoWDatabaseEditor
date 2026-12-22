using TheEngine.ECS;
using Hexa.NET.ImGui;
using TheEngine.Managers;
using TheEngine.Utils;
using TheMaths;

namespace TheEngine.Inspectors;

public class DrawTextDataInspector : IRefInspectorDrawer<UIManager.DrawTextData>
{
    private readonly Engine engine;

    public DrawTextDataInspector(Engine engine)
    {
        this.engine = engine;
    }

    public void Draw(Entity entity, ref UIManager.DrawTextData component)
    {
        ImGui.Columns(2, "drawtextdata_inspector"u8, false);

        ImGuiEx.TextUnformatted("Font\0"u8);
        ImGui.NextColumn();
        var fonts = engine.fontManager.Names;
        if (ImGui.BeginCombo("##font", fonts[component.font]))
        {
            for (int i = 0; i < fonts.Count; ++i)
            {
                if (ImGui.Selectable(fonts[i], i == component.font))
                    component.font = i;
            }
            ImGui.EndCombo();
        }
        ImGui.NextColumn();

        ImGuiEx.TextUnformatted("Text\0"u8);
        ImGui.NextColumn();
        var text = component.text.ToString();
        if (ImGui.InputText("##text"u8, ref text, 1024))
            engine.Strings.Set(ref component.text, text);
        ImGui.NextColumn();

        ImGuiEx.TextUnformatted("Font Size\0"u8);
        ImGui.NextColumn();
        var fontSize = component.fontSize;
        if (ImGui.InputFloat("##fontSize"u8, ref fontSize, 0.5f, 1.0f))
            component.fontSize = fontSize;
        ImGui.NextColumn();

        ImGuiEx.TextUnformatted("Pivot\0"u8);
        ImGui.NextColumn();
        var pivot = component.pivot;
        if (ImGui.InputFloat2("##pivot", ref pivot))
            component.pivot = pivot;
        ImGui.NextColumn();

        ImGui.Columns(1);

        ImGui.InputFloat("Lift"u8, ref component.lift, 0.05f, 0.25f);
        ImGui.InputFloat("Visibility distance"u8, ref component.visibilityDistance, 1f, 10f);
        ImGui.ColorEdit4("Color", ref component.color);
        ImGui.ColorEdit4("Border color", ref component.borderColor);
        ImGui.ColorEdit4("Background color", ref component.backgroundColor);
        ImGui.Checkbox("Speech bubble"u8, ref component.hasTail);
        ImGui.Checkbox("Keeps readable size"u8, ref component.keepsReadableSize);
        ImGui.Checkbox("Hidden by the world"u8, ref component.hiddenByWorld);
    }
}
