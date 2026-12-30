using Hexa.NET.ImGui;
using TheEngine;
using WDE.PacketViewer.Utils;

namespace WDE.SniffRenderer.Rendering;

public enum ReplayChatAction
{
    /// <summary>The replay goes to the time of the line, and selects who did it</summary>
    GoToMoment,
    ShowPacket,
    GoToActor,
    ShowSpell
}

/// <summary>What the user wants with a line of the chat window</summary>
public readonly record struct ReplayChatRequest(ReplayChatAction Action, JournalLine Line);

/// <summary>Everything that was said, what the player did, sounds and scenes and, when asked for, which spells creatures cast. Each line is a
/// link to its moment. What is said later than the time of the replay is grey.</summary>
public sealed class ReplayChatWindow
{
    public const float Height = 200;
    private const int MaxFilterLength = 128;
    private const float LaterOpacity = 0.4f;
    private const float SearchWidth = 130;
    private const string LineMenu = "##chatLineMenu";

    private readonly ReplayJournal journal;
    private readonly bool hasPacketDocument;
    private readonly ChatLineLayout layout = new();
    private readonly Func<int, bool> isShown;
    private readonly Func<int, float> heightOf;
    private ReplayChatRequest? request;

    // the lines which were cleared, and the last one which the replay came to
    private int cleared = -1;
    private int reached = -1;
    private int current = -1;
    private bool scrollToCurrent;
    private int menuLine = -1;

    // what the layout was made for
    private float layoutWidth;
    private bool isOutdated = true;

    private bool showCasts;
    private bool showWorldStates;
    private bool showLater;
    private string filter = "";

    public ReplayChatWindow(ReplayJournal journal, bool hasPacketDocument)
    {
        this.journal = journal;
        this.hasPacketDocument = hasPacketDocument;
        isShown = IsShown;
        heightOf = HeightOf;
    }

    /// <summary>What the user asked for since the last call</summary>
    public ReplayChatRequest? TakeRequest()
    {
        var taken = request;
        request = null;
        return taken;
    }

    private bool IsShown(int line) =>
        (showCasts || journal[line].Kind != JournalLineKind.Cast) &&
        (showWorldStates || journal[line].Kind != JournalLineKind.WorldState) &&
        (filter.Length == 0 || journal.GetText(line).Contains(filter, StringComparison.OrdinalIgnoreCase));

    private float HeightOf(int line) => ImGui.CalcTextSize(journal.GetText(line), false, layoutWidth).Y + ImGui.GetStyle().ItemSpacing.Y;

    private void MoveTo(long time)
    {
        int now = journal.LastUntil(time);
        if (now == current)
            return;
        current = now;
        scrollToCurrent = true;
        reached = Math.Max(reached, now);
        if (now < cleared) // what was cleared is said again
        {
            cleared = now;
            isOutdated = true;
        }
    }

    public void RenderGUI(long time)
    {
        MoveTo(time);

        ImGui.SetNextWindowSize(new System.Numerics.Vector2(420, Height), ImGuiCond.FirstUseEver);
        // lower left corner of the view, above the hint bar, under the Sniff Replay window (the right edge
        // belongs to the spawn inspector)
        var viewport = ImGui.GetMainViewport();
        ImGui.SetNextWindowPos(new System.Numerics.Vector2(viewport.Pos.X + 340, viewport.Pos.Y + viewport.Size.Y - 70),
            ImGuiCond.FirstUseEver, new System.Numerics.Vector2(0, 1));

        if (ImGui.Begin("Chat"u8))
        {
            RenderToolbar();
            ImGui.BeginChild("ScrollRegion"u8, new System.Numerics.Vector2(0, 0), ImGuiChildFlags.None, ImGuiWindowFlags.AlwaysVerticalScrollbar);
            RenderLines();
            RenderMenu();
            ImGui.EndChild();
        }
        ImGui.End();
    }

    private void RenderToolbar()
    {
        ImGui.SetNextItemWidth(SearchWidth);
        isOutdated |= ImGui.InputTextWithHint("##chatFilter"u8, "Search"u8, ref filter, MaxFilterLength);
        ImGui.SameLine();
        isOutdated |= ImGui.Checkbox("Casts"u8, ref showCasts);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Spells which creatures cast too"u8);
        ImGui.SameLine();
        isOutdated |= ImGui.Checkbox("States"u8, ref showWorldStates);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("Changes of world states too"u8);
        ImGui.SameLine();
        isOutdated |= ImGui.Checkbox("Later"u8, ref showLater);
        if (ImGui.IsItemHovered())
            ImGui.SetTooltip("The whole sniff, also what is still to come"u8);
        RenderClearButton();
    }

    private void RenderLines()
    {
        float width = ImGui.GetContentRegionAvail().X;
        if (isOutdated || width != layoutWidth)
        {
            layoutWidth = width;
            layout.Reset(cleared + 1);
            isOutdated = false;
            scrollToCurrent = true;
        }
        layout.Extend(showLater ? journal.Count - 1 : reached, isShown, heightOf);

        if (scrollToCurrent)
        {
            scrollToCurrent = false;
            ScrollTo(layout.LastRowUntil(current));
        }

        ImGui.PushTextWrapPos(0);
        float top = ImGui.GetScrollY(), bottom = top + ImGui.GetWindowHeight();
        for (int row = layout.RowAt(top); row < layout.Count && layout.TopOf(row) < bottom; ++row)
        {
            ImGui.SetCursorPosY(layout.TopOf(row));
            RenderLine(layout.LineAt(row));
        }
        ImGui.PopTextWrapPos();
        // so that the bar knows how much there is to scroll
        ImGui.SetCursorPosY(layout.Height);
        ImGui.Dummy(default);
    }

    private void ScrollTo(int row)
    {
        if (row < 0)
            return;
        float view = ImGui.GetWindowHeight();
        float scroll = ImGui.GetScrollY();
        if (layout.TopOf(row) < scroll || layout.BottomOf(row) > scroll + view)
            ImGui.SetScrollY(Math.Max(0, layout.BottomOf(row) - view));
    }

    private void RenderLine(int index)
    {
        var line = journal[index];
        var color = line.Color;
        if (index > current)
            color.W *= LaterOpacity;
        ImGui.PushStyleColor(ImGuiCol.Text, color);
        ImGui.TextUnformatted(journal.GetText(index));
        ImGui.PopStyleColor();
        if (!ImGui.IsItemHovered())
            return;

        ImGui.SetMouseCursor(ImGuiMouseCursor.Hand);
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        ImGui.GetWindowDrawList().AddLine(new System.Numerics.Vector2(min.X, max.Y), max, ImGui.GetColorU32(color), 1);
        ImGui.BeginTooltip();
        ImGuiEx.Text($"{TimeSpan.FromMilliseconds(line.Time):hh\\:mm\\:ss\\.fff}, packet #{line.Packet}");
        ImGui.TextDisabled("Click: the replay goes there. Right click: more"u8);
        ImGui.EndTooltip();
        if (ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            request = new ReplayChatRequest(ReplayChatAction.GoToMoment, line);
        else if (ImGui.IsMouseClicked(ImGuiMouseButton.Right))
        {
            menuLine = index;
            ImGui.OpenPopup(LineMenu);
        }
    }

    private void RenderMenu()
    {
        if (!ImGui.BeginPopup(LineMenu))
            return;
        var line = journal[menuLine];
        RenderMenuItem("Go to this moment"u8, ReplayChatAction.GoToMoment, in line);
        if (!line.Actor.IsEmpty() && !line.IsUnseen)
            RenderMenuItem("Go to who did it"u8, ReplayChatAction.GoToActor, in line);
        if (hasPacketDocument && line.Packet != 0)
            RenderMenuItem("Show in the sniff"u8, ReplayChatAction.ShowPacket, in line);
        if (line.Spell != 0)
            RenderMenuItem("Open the spell"u8, ReplayChatAction.ShowSpell, in line);
        if (ImGui.MenuItem("Copy the text"u8))
            ImGui.SetClipboardText(journal.GetText(menuLine));
        ImGui.EndPopup();
    }

    private void RenderMenuItem(ReadOnlySpan<byte> label, ReplayChatAction action, in JournalLine line)
    {
        if (ImGui.MenuItem(label))
            request = new ReplayChatRequest(action, line);
    }

    private void Clear()
    {
        cleared = reached = current;
        isOutdated = true;
    }

    /// <summary>At the right edge of the toolbar, next to the rest of it when the window is narrow.</summary>
    private void RenderClearButton()
    {
        var label = "Clear"u8;
        ImGui.SameLine();
        float width = ImGui.CalcTextSize(label).X + ImGui.GetStyle().FramePadding.X * 2;
        float free = ImGui.GetContentRegionAvail().X - width;
        if (free > 0)
            ImGui.SetCursorPosX(ImGui.GetCursorPosX() + free);
        ImGui.BeginDisabled(layout.Count == 0);
        if (ImGui.Button(label))
            Clear();
        ImGui.EndDisabled();
    }
}
