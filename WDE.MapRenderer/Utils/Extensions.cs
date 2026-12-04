using WDE.Common.Database;

namespace WDE.MapRenderer.Utils;

public static class Extensions
{
    public static uint GetRandomModel(this ICreatureTemplate template)
    {
        // any non-zero model slot counts (stopping at the first 0 gave model 0 - nothing drawn - for templates whose
        // first slot is empty but a later one isn't)
        int numberOfModels = 0;
        for (int i = 0; i < template.ModelsCount; ++i)
            if (template.GetModel(i) > 0)
                numberOfModels++;
        if (numberOfModels == 0)
            return 0;

        var pick = Random.Shared.Next(numberOfModels);
        for (int i = 0; i < template.ModelsCount; ++i)
        {
            var model = template.GetModel(i);
            if (model == 0)
                continue;
            if (pick-- == 0)
                return model;
        }
        return 0;
    }
}