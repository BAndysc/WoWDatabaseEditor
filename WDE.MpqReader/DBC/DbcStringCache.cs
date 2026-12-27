using WDE.Common.DBC;

namespace WDE.MpqReader.DBC;

/// <summary>
/// The texts of one table while it is taken in. A table keeps each text once and its rows point at it, so a text
/// which was seen (most often the empty one) is known by where it is: it is neither read nor looked up again.
/// </summary>
public sealed class DbcStringCache
{
    private readonly Dictionary<uint, ManagedString> known = new();

    public ManagedString Get(IDbcIterator row, int field)
    {
        uint offset = row.GetUInt(field);
        if (known.TryGetValue(offset, out var text))
            return text;
        text = ManagedString.Create(row.GetString(field));
        known[offset] = text;
        return text;
    }
}
