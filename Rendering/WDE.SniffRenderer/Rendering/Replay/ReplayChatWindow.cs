using Hexa.NET.ImGui;
using WDE.Common.Database;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Everything that was said, and what the player did.</summary>
public sealed class ReplayChatWindow
{
    public const float Height = 200;

    private readonly List<(CreatureTextType type, string text)> _messages = new();
    private bool _scrollToBottom = false;

    public void Clear() => _messages.Clear();

    public void AddMessage(CreatureTextType type, string text)
    {
        _messages.Add((type, text));
        _scrollToBottom = true; // Will trigger scrolling in next frame
    }

    public void RenderGUI()
    {
        
        ImGui.SetNextWindowSize(new System.Numerics.Vector2(420, Height), ImGuiCond.FirstUseEver);
        // lower left corner of the view, above the hint bar, under the Sniff Replay window (the right edge
        // belongs to the spawn inspector)
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(new System.Numerics.Vector2(viewport.Pos.X + 340, viewport.Pos.Y + viewport.Size.Y - 70),
            ImGuiCond.FirstUseEver, new System.Numerics.Vector2(0, 1));

        // Begin window
        if (ImGui.Begin("Chat"u8, ImGuiWindowFlags.AlwaysVerticalScrollbar))
        {
            // Child region for scrollable area, fill available width/height
            ImGui.BeginChild("ScrollRegion"u8, new System.Numerics.Vector2(0, 0));

            // Enable text wrapping
            ImGui.PushTextWrapPos(0);

            foreach (var msg in _messages)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, msg.type.GetTextColor());
                ImGui.TextUnformatted( msg.text);
                ImGui.PopStyleColor();
            }

            ImGui.PopTextWrapPos();

            // Auto-scroll to bottom
            if (_scrollToBottom)
            {
                ImGui.SetScrollHereY(1.0f); // 1.0 == bottom
                _scrollToBottom = false;
            }

            ImGui.EndChild();
        }
        ImGui.End();
    }
}
