using Hexa.NET.ImGui;

namespace WDE.SniffRenderer.Rendering;

/// <summary>The moments of a sniff which are worth going to: what the player did about quests, what it clicked on, and what was said.</summary>
public sealed class ReplayTimeline
{
    // going back while the replay plays would only find the event which has just passed
    private const long BackMarginMs = 1500;
    private const uint QuestColor = 0xFF30C8FF; // gold
    private const uint ClickColor = 0xD0FFD860; // light blue
    private const uint TextColor = 0x90FFFFFF;
    private const float QuestMarkHeight = 0.55f;
    private const float ClickMarkHeight = 0.42f;
    private const float TextMarkHeight = 0.3f;

    private readonly long[] questTimes;
    private readonly long[] textTimes;
    private readonly long[] clickTimes;
    private readonly long[] allTimes;

    public ReplayTimeline(SniffReplay replay)
    {
        var quests = new List<long>();
        var clicks = new List<long>();
        for (int i = 0; i < replay.PlayerUpdates.Count; ++i)
        {
            var (time, update) = replay.PlayerUpdates.GetEntry(i);
            if (update.UpdateKind is PlayerUpdateKind.QuestAccepted or PlayerUpdateKind.QuestCompleted or
                PlayerUpdateKind.QuestRewarded or PlayerUpdateKind.QuestFailed)
                quests.Add(time);
            else if (update.IsClick)
                clicks.Add(time);
        }

        var texts = new List<long>();
        foreach (var obj in replay.AllObjects.Values)
        {
            for (int i = 0; i < obj.Chats.Count; ++i)
            {
                var (time, chat) = obj.Chats.GetEntry(i);
                if (!chat.IsEmpty)
                    texts.Add(time);
            }
        }

        clicks.Sort();
        clickTimes = clicks.ToArray();
        quests.Sort();
        texts.Sort();
        questTimes = quests.ToArray();
        textTimes = texts.ToArray();
        allTimes = new long[questTimes.Length + textTimes.Length + clickTimes.Length];
        questTimes.CopyTo(allTimes, 0);
        textTimes.CopyTo(allTimes, questTimes.Length);
        clickTimes.CopyTo(allTimes, questTimes.Length + textTimes.Length);
        Array.Sort(allTimes);
    }

    public bool IsEmpty => allTimes.Length == 0;

    /// <summary>The first event after the time, null when there is none</summary>
    public long? FindNext(long time)
    {
        int index = Array.BinarySearch(allTimes, time + 1);
        if (index < 0)
            index = ~index;
        return index < allTimes.Length ? allTimes[index] : null;
    }

    /// <summary>The last event before the time, null when there is none</summary>
    public long? FindPrevious(long time)
    {
        int index = Array.BinarySearch(allTimes, time - BackMarginMs);
        if (index < 0)
            index = ~index;
        // equal times are next to each other: step before all of them
        while (index > 0 && allTimes[index - 1] >= time - BackMarginMs)
            index--;
        return index > 0 ? allTimes[index - 1] : null;
    }

    /// <summary>Marks the events on the bar of the slider which was drawn last.</summary>
    public void DrawMarks(long begin, long end)
    {
        if (end <= begin)
            return;
        var min = ImGui.GetItemRectMin();
        var max = ImGui.GetItemRectMax();
        // the grab of the slider doesn't reach the ends of the bar
        float padding = ImGui.GetStyle().GrabMinSize * 0.5f;
        float left = min.X + padding, width = max.X - min.X - 2 * padding;
        var drawList = ImGui.GetWindowDrawList();
        DrawMarks(drawList, textTimes, begin, end, left, width, max.Y, (max.Y - min.Y) * TextMarkHeight, TextColor);
        DrawMarks(drawList, clickTimes, begin, end, left, width, max.Y, (max.Y - min.Y) * ClickMarkHeight, ClickColor);
        DrawMarks(drawList, questTimes, begin, end, left, width, max.Y, (max.Y - min.Y) * QuestMarkHeight, QuestColor);
    }

    private static void DrawMarks(ImDrawListPtr drawList, long[] times, long begin, long end, float left, float width, float bottom, float height, uint color)
    {
        float last = float.NegativeInfinity;
        foreach (var time in times)
        {
            float x = MathF.Round(left + width * (time - begin) / (end - begin));
            if (x == last)
                continue; // many in one pixel
            last = x;
            drawList.AddLine(new System.Numerics.Vector2(x, bottom - height), new System.Numerics.Vector2(x, bottom), color);
        }
    }
}
