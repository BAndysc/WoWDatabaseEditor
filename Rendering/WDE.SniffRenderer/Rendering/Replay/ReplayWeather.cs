using WDE.MapRenderer.Managers.Weather;
using WDE.MpqReader.DBC;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Makes the weather in the view the one which the player had when the sniff was made.</summary>
public sealed class ReplayWeather : IDisposable
{
    // as long as the weather takes to change in the view: later it is there already, also when the replay jumps there
    private const long ChangeTakesMs = 12_000;

    private readonly ReplayScene scene;
    private readonly WeatherSystem weather;
    private readonly WeatherStore weathers;

    public ReplayWeather(ReplayScene scene, WeatherSystem weather, WeatherStore weathers)
    {
        this.scene = scene;
        this.weather = weather;
        this.weathers = weathers;
    }

    public void Update()
    {
        long time = scene.Clock.Time;
        int index = scene.Replay.Weather.GetIndexAt(time);
        if (index < 0)
        {
            weather.Tell(null, 0, true);
            return;
        }
        var (since, (state, intensity, abrupt)) = scene.Replay.Weather.GetEntry(index);
        weathers.TryGetValue(state, out var current);
        weather.Tell(current, intensity, abrupt || time - since > ChangeTakesMs);
    }

    public void Dispose() => weather.Tell(null, 0, true);
}
