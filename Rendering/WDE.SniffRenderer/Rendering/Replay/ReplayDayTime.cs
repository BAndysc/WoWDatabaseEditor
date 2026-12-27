using WDE.MapRenderer.Managers;
using WDE.MpqReader.DBC;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Makes it the time of the day in the view which it was in the game when the sniff was made.
/// The time which the user has in the settings is not touched: it is back when the replay is closed or this is turned off.</summary>
public sealed class ReplayDayTime : IDisposable
{
    private readonly ReplayScene scene;
    private readonly TimeManager timeManager;

    /// <summary>false = the view keeps its own time</summary>
    public bool Enabled = true;

    public ReplayDayTime(ReplayScene scene, TimeManager timeManager)
    {
        this.scene = scene;
        this.timeManager = timeManager;
    }

    /// <summary>false when the sniff doesn't say what time it was</summary>
    public bool IsKnown => scene.Replay.DayTime.Count > 0;

    public void Update()
    {
        timeManager.Override = Enabled && scene.Replay.GetDayTimeAt(scene.Clock.Time) is { } minutes ? Time.FromMinutes(minutes) : null;
    }

    public void Dispose() => timeManager.Override = null;
}
