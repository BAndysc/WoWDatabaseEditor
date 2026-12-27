using System.Diagnostics;
using TheEngine;
using TheEngine.Utils;

namespace WDE.MapRenderer.Managers;

/// <summary>The time of a frame for putting what was loaded into the scene, shared by everything which loads (and
/// unloads) at the same time.</summary>
public class LoadBudget
{
    private readonly Engine engine;
    private long frame = -1;
    private long start;

    public LoadBudget(Engine engine)
    {
        this.engine = engine;
    }

    /// <summary>Nobody sees the world now (another map is about to be loaded): what is unloaded goes at once</summary>
    public bool UnloadsAtOnce { get; set; }

    /// <summary><see cref="IsExceeded"/> for what is being unloaded</summary>
    public bool ShouldUnloadLater() => !UnloadsAtOnce && IsExceeded();

    /// <summary>Whether the rest has to wait for the next frame. The time counts from the first question in a
    /// frame.</summary>
    public bool IsExceeded()
    {
        if (engine.FrameCount != frame)
        {
            frame = engine.FrameCount;
            start = Stopwatch.GetTimestamp();
            return false;
        }
        // the other half is for the work which other threads hand over
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds >= TheEngineSynchronizationContext.FrameBudgetMs / 2;
    }
}
