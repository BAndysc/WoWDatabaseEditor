namespace WDE.ClientData.Spells;

/// <summary>
/// Reverse lookups over all spells, built once on first use (a few sorted int arrays): which spells trigger a spell,
/// and the spells of each spell family (for "modified by" / "affects" by family flags). Lookups return spans of the
/// arrays - no allocation.
/// </summary>
public sealed class SpellReverseIndex
{
    private readonly int[] triggerKeys;     // triggered spell id, sorted
    private readonly int[] triggerSpells;   // the spell whose effect triggers it
    private readonly int[] familyKeys;      // spell family, sorted
    private readonly int[] familySpells;    // spell id

    internal SpellReverseIndex(SpellSchema schema)
    {
        var count = schema.NameTable?.Count ?? 0;
        var triggers = new List<long>(count / 8);
        var families = new List<long>(count / 4);
        foreach (var row in schema.AllSpells())
        {
            var id = row.Id;
            foreach (var effect in schema.Effects(id))
            {
                var trigger = effect.GetLong(SpellFields.EffectTriggerSpell);
                if (trigger is > 0 and <= int.MaxValue)
                    triggers.Add(((long)trigger << 32) | (uint)id);
            }
            var family = schema.GetLong(id, SpellFields.SpellClassSet);
            if (family is > 0 and <= int.MaxValue)
                families.Add((family << 32) | (uint)id);
        }
        Split(triggers, out triggerKeys, out triggerSpells);
        Split(families, out familyKeys, out familySpells);
    }

    private static void Split(List<long> pairs, out int[] keys, out int[] values)
    {
        pairs.Sort();
        keys = new int[pairs.Count];
        values = new int[pairs.Count];
        for (int i = 0; i < pairs.Count; ++i)
        {
            keys[i] = (int)(pairs[i] >> 32);
            values[i] = (int)pairs[i];
        }
    }

    private static ReadOnlySpan<int> Range(int[] keys, int[] values, int key)
    {
        int lo = 0, hi = keys.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (keys[mid] < key) lo = mid + 1;
            else hi = mid;
        }
        int end = lo;
        while (end < keys.Length && keys[end] == key)
            end++;
        return values.AsSpan(lo, end - lo);
    }

    /// <summary>Spells with an effect triggering the spell (EffectTriggerSpell), ascending.</summary>
    public ReadOnlySpan<int> TriggeredBy(int spellId) => Range(triggerKeys, triggerSpells, spellId);

    /// <summary>Spells of a spell family (SpellClassSet), ascending.</summary>
    public ReadOnlySpan<int> SpellsOfFamily(int family) => Range(familyKeys, familySpells, family);
}
