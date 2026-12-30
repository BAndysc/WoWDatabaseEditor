using TheEngine.ECS;

namespace WDE.SniffRenderer.Rendering;

public struct ReplaySpeech : IComponentData
{
    /// <summary>Which of the recorded texts is shown, -1 = none was looked at yet</summary>
    public int Shown;

    public static ReplaySpeech Create() => new() { Shown = -1 };
}

/// <summary>Shows above the units what they say.</summary>
public sealed class ReplaySpeechSystem
{
    private const long SaidTogetherMs = 500;

    private readonly ReplayScene scene;
    private readonly ReplayJournal journal;

    public ReplaySpeechSystem(ReplayScene scene, ReplayJournal journal)
    {
        this.scene = scene;
        this.journal = journal;
    }

    public void Update(in ReplayClock clock)
    {
        foreach (var index in scene.Units)
        {
            var chats = scene.GetObject(index).Chats;
            ref var speech = ref scene.Get<ReplaySpeech>(index);
            int current = Math.Max(0, chats.GetIndexAt(clock.Time));
            if (current == speech.Shown && !clock.Jumped)
                continue;
            speech.Shown = current;
            var (time, message) = chats.GetEntry(current);
            if (message.IsEmpty)
            {
                scene.GetUnit(index).StopSaying();
                continue;
            }
            var speaker = scene.GetGuid(index);
            var text = journal.Fill(in message, speaker, clock.Time);
            // e.g. a line and what the raid is told: the second one doesn't take the place of the first
            if (current > 0 && chats.GetEntry(current - 1) is var (before, first) && !first.IsEmpty && time - before <= SaidTogetherMs)
                text = $"{journal.Fill(in first, speaker, clock.Time)}\n{text}";
            scene.GetUnit(index).Say(message.TextType, text);
        }
    }
}
