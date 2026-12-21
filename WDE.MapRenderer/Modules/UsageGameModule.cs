using TheEngine;
using TheEngine.Interfaces;
using WDE.Common;
using WDE.MapRenderer.Managers;

namespace WDE.MapRenderer.Modules;

/// <summary>
/// Reports how the 3D view performs on the user's machine: a "3d_perf" event
/// with the median FPS (while the editor has focus, the background cap would skew it), whether vsync
/// caps it, the render backend/GPU name, the 3D view size and the quality settings and game files version
/// (as they are at the report), sent every 10 minutes of the 3D view being open and when it closes.
/// USAGE is thread-safe by design, so calling it from the game thread is fine.
/// </summary>
public class UsageGameModule : IGameModule
{
    private const float SampleIntervalSeconds = 2;
    private static readonly TimeSpan ReportInterval = TimeSpan.FromMinutes(10);
    private const int MaxSamples = 10000;

    private readonly IStatsManager statsManager;
    private readonly Engine engine;
    private readonly IGameProperties gameProperties;
    private readonly IGameFiles gameFiles;

    private readonly List<float> fpsSamples = new();
    private float timeUntilNextSample = SampleIntervalSeconds;
    private DateTime lastReportTime = DateTime.UtcNow;

    public object? ViewModel => null;

    public UsageGameModule(IStatsManager statsManager, Engine engine, IGameProperties gameProperties, IGameFiles gameFiles)
    {
        this.statsManager = statsManager;
        this.engine = engine;
        this.gameProperties = gameProperties;
        this.gameFiles = gameFiles;
    }

    public void Initialize()
    {
    }

    public void Update(float delta)
    {
        timeUntilNextSample -= delta;
        if (timeUntilNextSample > 0)
            return;
        timeUntilNextSample = SampleIntervalSeconds;

        var frameTimeMs = statsManager.Counters.FrameTime.Average;
        if (engine.HostFocused && frameTimeMs > 0 && fpsSamples.Count < MaxSamples)
            fpsSamples.Add(1000.0f / (float)frameTimeMs);

        if (DateTime.UtcNow - lastReportTime >= ReportInterval)
            Report();
    }

    public void Dispose()
    {
        Report();
    }

    private void Report()
    {
        lastReportTime = DateTime.UtcNow;
        if (fpsSamples.Count < 5)
            return;

        fpsSamples.Sort();
        var median = fpsSamples[fpsSamples.Count / 2];
        fpsSamples.Clear();

        USAGE.Event("3d_perf",
            ("fps_median", (int)MathF.Round(median)),
            ("vsync", engine.VSync),
            ("gpu", engine.BackendName),
            ("game_files", gameFiles.WoWVersion.ToString()),
            ("megapixels", MathF.Round(statsManager.PixelSize.X * statsManager.PixelSize.Y / 100_000) / 10),
            ("shadows", !gameProperties.DisableShadows),
            ("texture_max_size", TextureMaxSize(gameProperties.TextureQuality)),
            ("view_distance", gameProperties.ViewDistanceModifier),
            ("doodads", !gameProperties.DontLoadDoodads),
            ("culling", gameProperties.ObjectCulling.ToString()));
    }

    // texture quality 0 loads textures at their full size, every next step halves the limit
    // (WoWTextureManager.SetQuality: 1 = 1024, 2 = 512, ...)
    private static string TextureMaxSize(int quality)
    {
        quality = Math.Clamp(quality, 0, 9);
        return quality == 0 ? "full" : (2048 >> quality).ToString();
    }
}
