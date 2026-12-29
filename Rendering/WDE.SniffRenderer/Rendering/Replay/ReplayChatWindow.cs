using Hexa.NET.ImGui;
using WDE.Common.Database;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Everything that was said, what the player did and, when asked for, which spells creatures cast.</summary>
public sealed class ReplayChatWindow
{
    public const float Height = 200;
    private static readonly System.Numerics.Vector4 CastColor = new(0.55f, 0.75f, 1f, 1);

    // a long fight with the casts shown writes thousands of lines, and all which are kept are laid out in every frame
    private const int MaxMessages = 1500;

    private readonly List<(System.Numerics.Vector4 Color, string Text, uint Spell)> messages = new();
    private uint requestedSpell;

    /// <summary>The spell whose line was clicked since the last call, 0 = none</summary>
    public uint TakeRequestedSpell()
    {
        uint spell = requestedSpell;
        requestedSpell = 0;
        return spell;
    }
    private bool scrollToBottom;

    /// <summary>Casts of creatures are written too. A fight has many: it is off until the user wants them.</summary>
    public bool ShowCasts;

    public void Clear() => messages.Clear();

    public void AddMessage(CreatureTextType type, string text) => Add(type.GetTextColor(), text);

    public void AddCast(string text, uint spell)
    {
        if (ShowCasts)
            Add(CastColor, text, spell);
    }

    private void Add(System.Numerics.Vector4 color, string text, uint spell = 0)
    {
        if (messages.Count >= MaxMessages)
            messages.RemoveRange(0, MaxMessages / 4);
        messages.Add((color, text, spell));
        scrollToBottom = true; // scrolled in the next frame
    }

    public void RenderGUI()
    {
        ImGui.SetNextWindowSize(new System.Numerics.Vector2(420, Height), ImGuiCond.FirstUseEver);
        // lower left corner of the view, above the hint bar, under the Sniff Replay window (the right edge
        // belongs to the spawn inspector)
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(new System.Numerics.Vector2(viewport.Pos.X + 340, viewport.Pos.Y + viewport.Size.Y - 70),
            ImGuiCond.FirstUseEver, new System.Numerics.Vector2(0, 1));

        if (ImGui.Begin("Chat"u8))
        {
            ImGui.Checkbox("Spells which creatures cast"u8, ref ShowCasts);
            RenderClearButton();
            ImGui.BeginChild("ScrollRegion"u8, new System.Numerics.Vector2(0, 0), ImGuiChildFlags.None, ImGuiWindowFlags.AlwaysVerticalScrollbar);
            ImGui.PushTextWrapPos(0);
            foreach (var (color, text, spell) in messages)
            {
                ImGui.PushStyleColor(ImGuiCol.Text, color);
                ImGui.TextUnformatted(text);
                ImGui.PopStyleColor();
                // a line about a spell is a link to its page
                if (spell != 0 && ImGui.IsItemHovered())
                {
                    ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
                    var min = ImGui.GetItemRectMin();
                    var max = ImGui.GetItemRectMax();
                    ImGui.GetWindowDrawList().AddLine(new System.Numerics.Vector2(min.X, max.Y), max, ImGui.GetColorU32(color), 1);
                    if (ImGui.IsItemClicked())
                        requestedSpell = spell;
                }
            }
            ImGui.PopTextWrapPos();

            if (scrollToBottom)
            {
                ImGui.SetScrollHereY(1.0f); // 1.0 == bottom
                scrollToBottom = false;
            }
            ImGui.EndChild();
        }
        ImGui.End();
    }

    /// <summary>At the right edge of the line of the checkbox, next to it when the window is narrow.</summary>
    private void RenderClearButton()
    {
        var label = "Clear"u8;
        ImGui.SameLine();
        float width = ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2;
        float free = ImGui.GetContentRegionAvail().X - width;
        if (free > 0)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + free);
        ImGui.BeginDisabled(messages.Count == 0);
        if (ImGui.Button(label))
            Clear();
        ImGui.EndDisabled();
    }
}
