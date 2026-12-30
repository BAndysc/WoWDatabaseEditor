using TheEngine;
using Hexa.NET.ImGui;
using TheEngine.ECS;
using TheEngine.Utils;

namespace WDE.SniffRenderer.Rendering;

/// <summary>The time of the replay. One entity has it, the parent of everything which is replayed.</summary>
public struct ReplayClock : IComponentData
{
    // things which happened in a longer step than this are not shown
    private const long MaxSteadyStepMs = 2000;

    /// <summary>Milliseconds since the start of the sniff</summary>
    public long Time;
    /// <summary>The part of the sniff which is replayed</summary>
    public long Begin, End;
    /// <summary>What the replayed objects show, -1 = nothing yet</summary>
    public long ShownTime;
    public float Speed;
    public bool Playing;
    /// <summary>Somebody went to another time: what has been said already can be said again</summary>
    public bool Jumped;
    /// <summary>The time goes forward without gaps, so everything that happens on the way is shown</summary>
    public bool Steady;
    /// <summary>The time doesn't move, but the objects have to be updated, e.g. it has been paused</summary>
    public bool Refresh;
    private float leftover;

    /// <param name="begin">where the replay begins, it stands there</param>
    /// <param name="end">where it ends</param>
    public static ReplayClock Create(long begin, long end) =>
        new() { Time = begin, Begin = begin, End = Math.Max(begin, end), ShownTime = -1, Speed = 1 }; // a replay of nothing has no length

    public readonly bool TimeChanged => Time != ShownTime;

    public void Seek(long time)
    {
        time = Math.Clamp(time, Begin, End);
        if (time == Time)
            return;
        Time = time;
        leftover = 0;
        Jumped = true;
    }

    public void SetSpeed(float speed)
    {
        if (speed == Speed)
            return;
        Jumped |= Math.Sign(speed) != Math.Sign(Speed);
        Speed = speed;
        Refresh = true;
    }

    public void SetPlaying(bool playing)
    {
        Refresh |= playing != Playing;
        Playing = playing;
    }

    public void Advance(float deltaMs)
    {
        if (!Playing)
            return;
        // short frames of a slow replay are less than a millisecond
        float step = Speed * deltaMs + leftover;
        long whole = (long)step;
        leftover = step - whole;
        Time = Math.Clamp(Time + whole, Begin, End);
    }

    /// <summary>To call before the objects are updated to the current time</summary>
    public void BeginUpdate(bool onReplayMap)
    {
        Steady = Playing && Speed > 0 && onReplayMap && ShownTime >= 0 && Time >= ShownTime && Time - ShownTime <= MaxSteadyStepMs;
    }

    public void EndUpdate()
    {
        ShownTime = Time;
        Jumped = false;
        Refresh = false;
    }
}

public sealed class ReplayClockInspector : IRefInspectorDrawer<ReplayClock>
{
    public void Draw(Entity entity, ref ReplayClock clock)
    {
        ImGuiEx.Text($"Time: {TimeSpan.FromMilliseconds(clock.Time):hh\\:mm\\:ss\\.fff}");
        bool playing = clock.Playing;
        if (ImGui.Checkbox("Playing"u8, ref playing))
            clock.SetPlaying(playing);
        float speed = clock.Speed;
        if (ImGui.SliderFloat("Speed"u8, ref speed, -8, 8) && speed != 0)
            clock.SetSpeed(speed);
    }
}
