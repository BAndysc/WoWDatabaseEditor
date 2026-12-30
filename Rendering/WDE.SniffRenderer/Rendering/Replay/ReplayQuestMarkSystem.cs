using TheEngine.ECS;
using WDE.Common.Database;
using WDE.MapRenderer.Managers;
using WDE.MapRenderer.Managers.Entities;
using WowPacketParser.Proto;
using StatusIcon = WDE.MapRenderer.Managers.StatusIconsManager.StatusIcon;
using QuestMarkColor = WDE.MapRenderer.Managers.StatusIconsManager.QuestMarkColor;

namespace WDE.SniffRenderer.Rendering;

public struct ReplayQuestMark : IComponentData
{
    /// <summary>Which of the recorded marks is shown, -1 = none yet</summary>
    public int Shown;

    /// <summary>Which of the recorded flags of the npc is shown, -1 = none yet</summary>
    public int ShownFlags;

    /// <summary>Which of the times when it sparkled or not is shown, -1 = none yet</summary>
    public int ShownSparkles;

    public static ReplayQuestMark Create() => new() { Shown = -1, ShownFlags = -1, ShownSparkles = -1 };
}

/// <summary>Shows the marks of quests above the units and gameobjects as the player had them, and who could be clicked. Who the server said nothing about keeps
/// what the database knows.</summary>
public sealed class ReplayQuestMarkSystem
{
    private readonly ReplayScene scene;
    private readonly StatusIconsManager icons;

    public ReplayQuestMarkSystem(ReplayScene scene, StatusIconsManager icons)
    {
        this.scene = scene;
        this.icons = icons;
    }

    public bool Shown
    {
        get => icons.ShowToldQuestMarks;
        set => icons.ShowToldQuestMarks = value;
    }

    public void Update(in ReplayClock clock)
    {
        foreach (var index in scene.Units)
        {
            Update(index, scene.GetUnit(index), clock.Time);
            UpdateClickable(index, clock.Time);
            UpdateSparkles(index, scene.GetUnit(index), clock.Time);
        }
        foreach (var index in scene.GameObjects)
        {
            Update(index, scene.GetGameObject(index), clock.Time);
            UpdateSparkles(index, scene.GetGameObject(index), clock.Time);
        }
    }

    private void Update(int index, WorldObjectInstance instance, long time)
    {
        var marks = scene.GetObject(index).QuestMark;
        if (marks.Count == 0)
            return;
        ref var mark = ref scene.Get<ReplayQuestMark>(index);
        // before the server said it the first time: the client asked a moment after it saw the object
        int current = Math.Max(0, marks.GetIndexAt(time));
        if (current == mark.Shown)
            return;
        mark.Shown = current;
        var (icon, color) = GetLook(marks.GetEntry(current).Value);
        icons.SetQuestMark(instance, icon, color);
    }

    private void UpdateClickable(int index, long time)
    {
        var flags = scene.GetObject(index).NpcFlags;
        if (flags.Count == 0)
            return;
        ref var mark = ref scene.Get<ReplayQuestMark>(index);
        int current = Math.Max(0, flags.GetIndexAt(time));
        if (current == mark.ShownFlags)
            return;
        mark.ShownFlags = current;
        icons.SetTold(scene.GetUnit(index), StatusIcon.SpellClick, flags.GetEntry(current).Value.HasFlag(GameDefines.NpcFlags.SpellClick));
    }

    private void UpdateSparkles(int index, WorldObjectInstance instance, long time)
    {
        var sparkles = scene.GetObject(index).Sparkles;
        if (sparkles.Count == 0)
            return;
        ref var mark = ref scene.Get<ReplayQuestMark>(index);
        int current = Math.Max(0, sparkles.GetIndexAt(time));
        if (current == mark.ShownSparkles)
            return;
        mark.ShownSparkles = current;
        icons.SetTold(instance, StatusIcon.Sparkle, sparkles.GetEntry(current).Value);
    }

    /// <summary>Off = who can be clicked isn't marked</summary>
    public bool ClickableShown
    {
        get => icons.ShowsTold(StatusIcon.SpellClick);
        set => icons.ShowTold(StatusIcon.SpellClick, value);
    }

    /// <summary>Off = corpses with loot and objects for quests aren't marked</summary>
    public bool SparklesShown
    {
        get => icons.ShowsTold(StatusIcon.Sparkle);
        set => icons.ShowTold(StatusIcon.Sparkle, value);
    }

    private static (StatusIcon? Icon, QuestMarkColor Color) GetLook(QuestGiverMark mark) => mark switch
    {
        QuestGiverMark.QuestMarkAvailable => (StatusIcon.QuestGiver, QuestMarkColor.Yellow),
        QuestGiverMark.QuestMarkAvailableRepeatable => (StatusIcon.QuestGiver, QuestMarkColor.Blue),
        // the client doesn't show the trivial ones, here it is good to know who has quests
        QuestGiverMark.QuestMarkFuture or QuestGiverMark.QuestMarkTrivial => (StatusIcon.QuestGiver, QuestMarkColor.Grey),
        QuestGiverMark.QuestMarkUnfinished => (StatusIcon.QuestEnder, QuestMarkColor.Grey),
        QuestGiverMark.QuestMarkReward => (StatusIcon.QuestEnder, QuestMarkColor.Yellow),
        QuestGiverMark.QuestMarkRewardRepeatable => (StatusIcon.QuestEnder, QuestMarkColor.Blue),
        _ => (null, QuestMarkColor.Yellow)
    };

    public static string GetName(QuestGiverMark mark) => mark switch
    {
        QuestGiverMark.QuestMarkFuture => "later",
        QuestGiverMark.QuestMarkTrivial => "too easy",
        QuestGiverMark.QuestMarkAvailable => "available",
        QuestGiverMark.QuestMarkAvailableRepeatable => "available, repeatable",
        QuestGiverMark.QuestMarkUnfinished => "taken, not done yet",
        QuestGiverMark.QuestMarkReward => "done, can be handed in",
        QuestGiverMark.QuestMarkRewardRepeatable => "can be handed in again and again",
        _ => "none"
    };
}
