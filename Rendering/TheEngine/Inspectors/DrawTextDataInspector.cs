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

        ImGuiEx.TextUnformatted("Visibility Distance\0"u8);
        ImGui.NextColumn();
        var visDist = MathF.Sqrt(component.visibilityDistanceSquare);
        if (ImGui.InputFloat("##visDist"u8, ref visDist, 1f, 10f))
            component.visibilityDistanceSquare = visDist * visDist;
        ImGui.NextColumn();

        ImGuiEx.TextUnformatted("Font Color\0"u8);
        ImGui.NextColumn();
        ImGui.ColorEdit4("##fontColor", ref component.fontColor);
        ImGui.NextColumn();

        ImGuiEx.TextUnformatted("Background Color\0"u8);
        ImGui.NextColumn();
        bool hasBackground = component.backgroundColor.HasValue;
        if (ImGui.Checkbox("##hasBg"u8, ref hasBackground))
            component.backgroundColor = hasBackground ? Vector4.One : null;
        if (component.backgroundColor.HasValue)
        {
            ImGui.SameLine();
            var bgColor = component.backgroundColor.Value;
            if (ImGui.ColorEdit4("##bgColor", ref bgColor))
                component.backgroundColor = bgColor;
        }
        ImGui.NextColumn();

        ImGui.Columns(1);
    }
}
