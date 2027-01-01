using Hexa.NET.ImGui;
using TheEngine.Managers;
using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.PacketViewer.Utils;

namespace WDE.SniffRenderer.Rendering;

/// <summary>How the player gets on with the quests, in short: "Wolf slain: 3/8". It is done when
/// nothing is missing any more.</summary>
public readonly record struct QuestMessage(long Time, string Text, bool IsDone);

/// <summary>The yellow lines at the top of the view which tell how the player gets on with the quests, as the game shows
/// them. What is shown comes from the time of the replay alone.</summary>
public sealed class ReplayQuestMessages
{
    private const long ShownMs = 5000;
    private const long FadeMs = 1500;
    private const int MaxShown = 5;
    // of the height of the view
    private const float Top = 0.14f;
    private const float FontScale = 1.45f;
    // the ground can be as bright as the text
    private static readonly System.Numerics.Vector2[] OutlineSides = [new(-1.5f, 0), new(1.5f, 0), new(0, -1.5f), new(1.5f, 2)];
    private static readonly Vector4 Color = new(1, 0.86f, 0.1f, 1);
    private static readonly Vector4 DoneColor = new(0.55f, 1, 0.35f, 1);

    private readonly ReplayScene? scene;
    private readonly IEngineView? gameView;
    private readonly List<QuestMessage> messages = new();

    /// <summary>So low the lines are as long as some are shown: they don't jump when a frame gets smaller.</summary>
    private float lowest;

    /// <summary>Off = none is drawn</summary>
    public bool Enabled = true;

    public ReplayQuestMessages(ReplayScene scene, ReplayNames names, IEngineView gameView) : this(scene.Replay, names)
    {
        this.scene = scene;
        this.gameView = gameView;
    }

    /// <summary>Only the messages, with nowhere to draw them</summary>
    public ReplayQuestMessages(SniffReplay replay, ReplayNames names)
    {
        var active = FindActiveAtStart(replay);
        for (int i = 0; i < replay.PlayerUpdates.Count; ++i)
        {
            var (time, update) = replay.PlayerUpdates.GetEntry(i);
            switch (update.UpdateKind)
            {
                case PlayerUpdateKind.QuestAccepted:
                    active.Add(update.QuestId);
                    messages.Add(new QuestMessage(time, "Quest accepted: " + names.OfQuest(update.QuestId), false));
                    break;
                case PlayerUpdateKind.QuestCompleted:
                    messages.Add(new QuestMessage(time, names.OfQuest(update.QuestId) + ": objectives complete", true));
                    break;
                case PlayerUpdateKind.QuestRewarded:
                    active.Remove(update.QuestId);
                    messages.Add(new QuestMessage(time, names.OfQuest(update.QuestId) + " completed", true));
                    break;
                case PlayerUpdateKind.QuestFailed:
                    messages.Add(new QuestMessage(time, names.OfQuest(update.QuestId) + " failed", false));
                    break;
                case PlayerUpdateKind.LevelGained:
                    messages.Add(new QuestMessage(time, $"Level {update.Amount} reached", true));
                    break;
                case PlayerUpdateKind.AreaExplored:
                    messages.Add(new QuestMessage(time, $"Discovered: {names.OfArea(update.AreaId)}", false));
                    break;
                case PlayerUpdateKind.QuestCredit when update.Credit is { } credit:
                    messages.Add(new QuestMessage(time, names.OfCredit(update.QuestId, credit), credit.Required > 0 && credit.Count >= credit.Required));
                    break;
                case PlayerUpdateKind.ItemGained when update.Gain is { } gain:
                    AddItem(replay, names, active, time, gain);
                    break;
            }
        }
    }

    public IReadOnlyList<QuestMessage> Messages => messages;

    // the player had them already: they are not accepted in the sniff, but something comes of them
    private static HashSet<uint> FindActiveAtStart(SniffReplay replay)
    {
        var active = new HashSet<uint>();
        var accepted = new HashSet<uint>();
        for (int i = 0; i < replay.PlayerUpdates.Count; ++i)
        {
            var update = replay.PlayerUpdates.GetEntry(i).Value;
            if (update.UpdateKind == PlayerUpdateKind.QuestAccepted)
                accepted.Add(update.QuestId);
            else if (update.UpdateKind is (PlayerUpdateKind.QuestCredit or PlayerUpdateKind.QuestRewarded or PlayerUpdateKind.QuestCompleted) && !accepted.Contains(update.QuestId))
                active.Add(update.QuestId);
        }
        return active;
    }

    // the server doesn't tell it: the client counts the items on its own
    private void AddItem(SniffReplay replay, ReplayNames names, HashSet<uint> active, long time, SniffItemGain gain)
    {
        foreach (var quest in active)
        {
            if (!replay.QuestObjectives.TryGetValue(quest, out var objectives))
                continue;
            foreach (var objective in objectives)
            {
                if (objective.Type != QuestObjectiveType.Item || objective.ObjectId != gain.Item.Item || objective.Amount <= 0)
                    continue;
                // the message of the last one comes once, whatever is taken after it
                if (gain.InInventory >= objective.Amount + gain.Item.Count)
                    continue;
                var count = Math.Min(gain.InInventory, (uint)objective.Amount);
                messages.Add(new QuestMessage(time, $"{objective.Description ?? names.OfLoot(gain.Item)}: {count}/{objective.Amount}", count == objective.Amount));
            }
        }
    }

    /// <param name="frames">the right bottom corner of the frames of the units, the lines stay out of them</param>
    public unsafe void Draw(System.Numerics.Vector2 frames)
    {
        if (!Enabled || scene is not { IsOnMap: true } || gameView == null)
            return;
        long now = scene.Clock.Time;
        int last = messages.LastUntil(now, static message => message.Time);
        if (last < 0 || now - messages[last].Time >= ShownMs)
        {
            lowest = 0;
            return;
        }

        if (ImGui.Begin("3D"u8))
        {
            var view = gameView.ViewRect;
            var drawList = ImGui.GetWindowDrawList();
            var font = ImGui.GetFont();
            float size = ImGui.GetFontSize() * FontScale;
            float widest = 0;
            for (int i = last; i >= 0 && i > last - MaxShown && now - messages[i].Time < ShownMs; --i)
                widest = Math.Max(widest, ImGui.CalcTextSize(messages[i].Text).X * FontScale);
            if (view.X + (view.Width - widest) / 2 < frames.X)
                lowest = Math.Max(lowest, frames.Y + size / 2);
            float y = Math.Max(view.Y + view.Height * Top, lowest);
            // the newest on top, as in the game
            for (int i = last; i >= 0 && i > last - MaxShown && now - messages[i].Time < ShownMs; --i)
            {
                var message = messages[i];
                float alpha = Math.Clamp((ShownMs - (now - message.Time)) / (float)FadeMs, 0, 1);
                var width = ImGui.CalcTextSize(message.Text).X * FontScale;
                var at = new System.Numerics.Vector2(view.X + (view.Width - width) / 2, y);
                var color = message.IsDone ? DoneColor : Color;
                uint outline = ImGui.ColorConvertFloat4ToU32(new System.Numerics.Vector4(0, 0, 0, 0.7f * alpha));
                foreach (var side in OutlineSides)
                    drawList.AddText(font, size, at + side, outline, message.Text);
                drawList.AddText(font, size, at, ImGui.ColorConvertFloat4ToU32(new System.Numerics.Vector4(color.X, color.Y, color.Z, alpha)), message.Text);
                y += size * 1.2f;
            }
        }
        ImGui.End();
    }
}
