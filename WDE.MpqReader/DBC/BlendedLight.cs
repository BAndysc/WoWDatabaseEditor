using TheMaths;
using WDE.MpqReader.Structures;

namespace WDE.MpqReader.DBC;

public readonly record struct SkyboxWeight(uint Id, float Weight);

/// <summary>
/// Light at a place and time: the light of the whole map with the lights of the areas around the place
/// mixed in, the nearest one last. Meant to be reused every frame, doesn't allocate.
/// </summary>
public class BlendedLight
{
    public const int MaxSkyboxes = 3;
    private const int ColorsCount = 20;
    private const int FloatsCount = 11;
    // which of the lights of a place is the one of a storm
    private const int StormParams = 2;

    private readonly Vector3[] colors = new Vector3[ColorsCount];
    private readonly float[] floats = new float[FloatsCount];
    private readonly SkyboxWeight[] skyboxes = new SkyboxWeight[MaxSkyboxes];
    private readonly List<(DbcLight light, float distance)> areas = new();
    private int skyboxesCount;

    /// <summary>false = there is no light on the map</summary>
    public bool HasLight { get; private set; }

    /// <summary>In the order they are drawn</summary>
    public ReadOnlySpan<SkyboxWeight> Skyboxes => skyboxes.AsSpan(0, skyboxesCount);

    public Vector4 GetColor(LightIntParamType type) => new(colors[(int)type], 1);

    public float GetFloat(LightFloatParamType type) => floats[(int)type];

    /// <param name="zones">the outlines with lights of their own</param>
    /// <param name="zoneLights">the light of each of them</param>
    /// <param name="mapLights">all the lights of the map</param>
    /// <param name="position">the place</param>
    /// <param name="time">the time of the day</param>
    /// <param name="storm">how much of the light of a storm there is, 0 - 1</param>
    public void Calculate(List<DbcLight> mapLights, Vector3 position, Time time, List<ZoneLight>? zones = null, List<DbcLight>? zoneLights = null, float storm = 0)
    {
        HasLight = false;
        skyboxesCount = 0;
        areas.Clear();
        Array.Clear(colors);
        Array.Clear(floats);

        DbcLight? background = null, nearest = null;
        float nearestDistance = float.MaxValue;
        foreach (var light in mapLights)
        {
            if (light.LightParams[0] == null)
                continue;
            if (light.IsGlobal)
            {
                background ??= light;
                continue;
            }

            var distance = Vector3.Distance(new Vector3(light.X, light.Y, light.Z), position);
            if (distance < nearestDistance)
            {
                nearestDistance = distance;
                nearest = light;
            }
            if (distance < light.FalloffEnd)
                InsertArea(light, distance);
        }

        background ??= nearest;
        if (background == null)
            return;

        HasLight = true;
        Mix(background, 1, time, storm);
        if (zones != null && zoneLights != null)
        {
            for (int i = 0; i < zones.Count; ++i)
                Mix(zoneLights[i], zones[i].GetWeight(position), time, storm);
        }
        foreach (var (light, distance) in areas)
            Mix(light, GetAreaWeight(distance, light.FalloffStart, light.FalloffEnd), time, storm);
    }

    public static float GetAreaWeight(float distance, float falloffStart, float falloffEnd)
    {
        if (distance <= falloffStart)
            return 1;
        if (distance >= falloffEnd)
            return 0;
        return (falloffEnd - distance) / (falloffEnd - falloffStart);
    }

    // the farthest first
    private void InsertArea(DbcLight light, float distance)
    {
        int index = areas.Count;
        while (index > 0 && areas[index - 1].distance < distance)
            index--;
        areas.Insert(index, (light, distance));
    }

    private void Mix(DbcLight place, float weight, Time time, float storm)
    {
        if (weight <= 0)
            return;
        var light = place.LightParams[0]!;
        // a place without a light for storms looks the same in every weather
        var stormy = storm > 0 ? place.LightParams[StormParams] : null;
        for (int i = 0; i < Math.Min(ColorsCount, light.IntParams.Length); ++i)
        {
            if (light.IntParams[i] is not { Count: > 0 } color)
                continue;
            var value = ToVector(color.GetAtTime(time));
            if (stormy?.IntParams[i] is { Count: > 0 } stormyColor)
                value = Vector3.Lerp(value, ToVector(stormyColor.GetAtTime(time)), storm);
            colors[i] = Vector3.Lerp(colors[i], value, weight);
        }
        for (int i = 0; i < Math.Min(FloatsCount, light.FloatParams.Length); ++i)
        {
            if (light.FloatParams[i] is not { Count: > 0 } param)
                continue;
            float value = param.GetAtTime(time);
            if (stormy?.FloatParams[i] is { Count: > 0 } stormyParam)
                value += (stormyParam.GetAtTime(time) - value) * storm;
            floats[i] += (value - floats[i]) * weight;
        }
        MixSkybox(light.LightSkyboxID, weight);
        if (stormy != null && stormy.LightSkyboxID != light.LightSkyboxID)
            MixSkybox(stormy.LightSkyboxID, weight * storm);
    }

    private static Vector3 ToVector(CArgb color) => new Vector3(color.r, color.g, color.b) / 255f;

    private void MixSkybox(uint id, float weight)
    {
        // the new one appears over the others, which go away once it is mostly there
        float othersLeft = id == 0 ? 1 - weight : Math.Min(1, 2 * (1 - weight));
        int left = 0;
        float current = 0;
        for (int i = 0; i < skyboxesCount; ++i)
        {
            var skybox = skyboxes[i];
            if (skybox.Id == id)
            {
                current = skybox.Weight;
                continue;
            }
            if (skybox.Weight * othersLeft > 0)
                skyboxes[left++] = skybox with { Weight = skybox.Weight * othersLeft };
        }
        skyboxesCount = left;
        if (id == 0)
            return;

        if (skyboxesCount == MaxSkyboxes)
        {
            // the lowest one is the least visible
            skyboxes.AsSpan(1).CopyTo(skyboxes);
            skyboxesCount--;
        }
        skyboxes[skyboxesCount++] = new SkyboxWeight(id, Math.Min(1, current + weight));
    }
}
