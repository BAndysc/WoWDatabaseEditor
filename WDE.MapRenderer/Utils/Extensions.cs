using WDE.Common.Database;

namespace WDE.MapRenderer.Utils;

public static class Extensions
{
    /// <summary>One of the models of the creature, picked the way the server does it. 0 = it has none.</summary>
    public static uint GetRandomModel(this ICreatureTemplate template) => template.PickModel(Random.Shared.NextSingle());

    /// <param name="roll">0 to 1, which one of them</param>
    /// <param name="template">the creature</param>
    public static uint PickModel(this ICreatureTemplate template, float roll)
    {
        // any non-zero model slot counts (stopping at the first 0 gave model 0 - nothing drawn - for templates whose
        // first slot is empty but a later one isn't)
        float sum = 0;
        int count = 0;
        for (int i = 0; i < template.ModelsCount; ++i)
        {
            if (template.GetModel(i) == 0)
                continue;
            count++;
            sum += Math.Max(0, template.GetModelProbability(i));
        }

        uint last = 0;
        var left = roll * (sum > 0 ? sum : count);
        for (int i = 0; i < template.ModelsCount; ++i)
        {
            var model = template.GetModel(i);
            var probability = sum > 0 ? template.GetModelProbability(i) : 1;
            if (model == 0 || probability <= 0)
                continue;
            last = model;
            left -= probability;
            if (left < 0)
                break;
        }
        return last;
    }

    /// <summary>How big the creature is with this model</summary>
    public static float GetScale(this ICreatureTemplate template, uint displayId)
    {
        // creature_template scale <= 0 means "default" (cmangos classic stores 0 for most creatures; TrinityCore resets
        // it to 1 on load) - taken literally, every such creature was scaled to nothing and invisible in the 3D view
        var scale = template.Scale > 0 ? template.Scale : 1;
        for (int i = 0; i < template.ModelsCount; ++i)
            if (template.GetModel(i) == displayId && displayId != 0)
                return template.GetModelScale(i) is > 0 and var ofModel ? scale * ofModel : scale;
        return scale;
    }
}
