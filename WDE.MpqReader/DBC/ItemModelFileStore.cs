using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>
/// The models of worn items in the clients which keep several files for one model: a helm for every race and sex,
/// a shoulder for the left and for the right side. Tells which of the files is for whom.
/// </summary>
public class ItemModelFileStore
{
    private readonly record struct Candidate(int File, sbyte Sex, sbyte Race, sbyte Position);

    private readonly Dictionary<int, (int Start, int Count)> ranges = new();
    private Candidate[] candidates = Array.Empty<Candidate>();

    public ItemModelFileStore()
    {
    }

    /// <param name="models">ModelFileData: the files of a model</param>
    /// <param name="components">ComponentModelFileData: for which sex, race and side a file is</param>
    public ItemModelFileStore(IWDC models, IWDC components)
    {
        var known = new Dictionary<int, Candidate>((int)components.RecordCount);
        foreach (var row in components)
            known[row.Id] = new Candidate(row.Id, (sbyte)row.GetByte("GenderIndex"), (sbyte)row.GetByte("RaceID"), row.GetSByte("PositionIndex"));

        // only the files which are for somebody: the others have nothing to choose from
        var found = new List<(int Resource, Candidate Candidate)>(known.Count);
        foreach (var row in models)
        {
            if (known.TryGetValue(row.Id, out var candidate))
                found.Add((row.GetInt("ModelResourcesID"), candidate));
        }
        found.Sort(static (a, b) => a.Resource.CompareTo(b.Resource));

        candidates = new Candidate[found.Count];
        for (int i = 0; i < found.Count; ++i)
        {
            candidates[i] = found[i].Candidate;
            int resource = found[i].Resource;
            ranges[resource] = ranges.TryGetValue(resource, out var range) ? (range.Start, range.Count + 1) : (i, 1);
        }
    }

    /// <summary>The file of the model for a character of the race and the sex, on the side (0 = left, 1 = right,
    /// -1 = it has no side). 0 when the model has no file which is for somebody: it then has only one.</summary>
    public int GetFile(int modelResource, int race, int sex, int position)
    {
        if (!ranges.TryGetValue(modelResource, out var range))
            return 0;
        int best = 0;
        int bestScore = -1;
        for (int i = range.Start; i < range.Start + range.Count; ++i)
        {
            ref readonly var candidate = ref candidates[i];
            // sex: 0 male, 1 female, the rest is for both
            bool sexFits = candidate.Sex == sex || candidate.Sex is < 0 or > 1;
            bool raceFits = candidate.Race == race || candidate.Race == 0;
            bool sideFits = candidate.Position == position || candidate.Position < 0 || position < 0;
            if (!sexFits || !raceFits || !sideFits)
                continue;
            int score = (candidate.Race == race ? 4 : 0) + (candidate.Sex == sex ? 2 : 0) + (candidate.Position == position ? 1 : 0);
            if (score > bestScore)
            {
                bestScore = score;
                best = candidate.File;
            }
        }
        return best;
    }
}
