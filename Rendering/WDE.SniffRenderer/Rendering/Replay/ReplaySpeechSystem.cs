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
            var message = chats.GetEntry(current).Value;
            if (message.IsEmpty)
                scene.GetUnit(index).StopSaying();
            else
                scene.GetUnit(index).Say(message.TextType, journal.Fill(in message, scene.GetGuid(index), clock.Time));
        }
    }
}
