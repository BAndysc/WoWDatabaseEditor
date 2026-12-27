using DBDefsLib;

namespace WDE.ClientData;

public enum ClientColumnType : byte
{
    Int,
    UInt,
    Float,
    String,
    LocString
}

internal enum ColumnKind : byte
{
    /// <summary>The record id (from the id list, or an inline id field)</summary>
    Id,
    /// <summary>The non-inline relation (parent) id from the relationship map</summary>
    Relation,
    /// <summary>A field stored in the record</summary>
    Field
}

/// <summary>Where a column lives in a specific file - produced by the file's format from the .dbd definition.</summary>
internal struct ColumnLocation
{
    public ColumnKind Kind;
    public ClientColumnType Type;
    /// <summary>WDC: the physical field index. WDBC: the byte offset in the record.</summary>
    public int Field;
    /// <summary>WDBC: bytes per element (a locstring element spans all its locale slots).</summary>
    public int ElementBytes;
    public int ElementCount;
    /// <summary>Bits of the value (.dbd size, 0 = 32), for sign extension</summary>
    public int Bits;
    public bool Signed;
}

/// <summary>
/// A client data file (DBC/DB2) opened for on-demand reads: only the record ids and offsets are indexed, every
/// field is decoded when read, straight from the memory mapping.
/// </summary>
public abstract class ClientDataFile : IDisposable
{
    internal readonly MappedFile Data;

    /// <summary>Record id per (virtual) record - copy table rows are extra records reusing their source's data.</summary>
    protected int[] ids = Array.Empty<int>();

    // id -> record: a dense array (id - minId -> record + 1) when the ids are compact, else sorted pairs
    private int denseMin;
    private int[]? dense;
    private int[]? sortedIds;
    private int[]? sortedRecords;

    private protected ClientDataFile(MappedFile data)
    {
        Data = data;
    }

    public abstract string Format { get; }

    /// <summary>Layout hash of the file (WDB5+), 0 for WDBC - picks the .dbd version.</summary>
    public abstract uint LayoutHash { get; }

    public int RecordCount => ids.Length;

    public int GetId(int record) => ids[record];

    public bool TryGetRecord(int id, out int record)
    {
        if (dense != null)
        {
            var index = (long)id - denseMin;
            if (index >= 0 && index < dense.Length && dense[index] != 0)
            {
                record = dense[index] - 1;
                return true;
            }
            record = -1;
            return false;
        }

        var found = Array.BinarySearch(sortedIds!, id);
        record = found >= 0 ? sortedRecords![found] : -1;
        return found >= 0;
    }

    /// <summary>Builds the id lookup once the format has filled <see cref="ids"/>.</summary>
    protected void BuildIdLookup()
    {
        if (ids.Length == 0)
        {
            dense = Array.Empty<int>();
            return;
        }

        int min = int.MaxValue, max = int.MinValue;
        foreach (var id in ids)
        {
            if (id < min) min = id;
            if (id > max) max = id;
        }

        long span = (long)max - min + 1;
        // a dense array costs 4 bytes per id in the range: worth it while the range is at most ~4x the rows
        if (span <= Math.Max(1024, ids.Length * 4L))
        {
            denseMin = min;
            dense = new int[span];
            for (int i = 0; i < ids.Length; ++i)
                dense[ids[i] - min] = i + 1;
            return;
        }

        sortedIds = (int[])ids.Clone();
        sortedRecords = new int[ids.Length];
        for (int i = 0; i < sortedRecords.Length; ++i)
            sortedRecords[i] = i;
        Array.Sort(sortedIds, sortedRecords);
    }

    /// <summary>Maps the .dbd columns of the chosen version to locations in this file.</summary>
    internal abstract ColumnLocation[] Bind(Structs.DBDefinition definition, Structs.VersionDefinitions version, int locStringSize);

    internal abstract ulong ReadRaw(int record, in ColumnLocation column, int element);

    /// <summary>File offset of a string value, -1 when the value is empty / not found.</summary>
    internal abstract long StringPosition(int record, in ColumnLocation column, int element, int locale);

    internal string ReadString(int record, in ColumnLocation column, int element, int locale)
    {
        var position = StringPosition(record, column, element, locale);
        return position < 0 ? "" : Data.CString(position) ?? "";
    }

    internal ReadOnlySpan<byte> ReadStringUtf8(int record, scoped in ColumnLocation column, int element, int locale)
    {
        var position = StringPosition(record, column, element, locale);
        return position < 0 ? ReadOnlySpan<byte>.Empty : Data.CStringSpan(position);
    }

    /// <summary>The relation (parent id) of a record, 0 when none.</summary>
    internal virtual int GetRelation(int record) => 0;

    public void Dispose() => Data.Dispose();

    /// <summary>Opens a file of any supported format, picked by its magic.</summary>
    public static ClientDataFile Open(string path) => Open(new MappedFile(path), path);

    /// <summary>The same for a file which is already in memory; <paramref name="name"/> is only for messages.</summary>
    public static ClientDataFile Open(byte[] content, string name) => Open(new MappedFile(content), name);

    private static ClientDataFile Open(MappedFile data, string path)
    {
        try
        {
            if (data.Length < 4)
                throw new InvalidDataException($"{path} is not a client data file");
            var magic = data.U32(0);
            return magic switch
            {
                0x43424457 => new WdbcFile(data),                 // WDBC
                0x32424457 => new WdbcFile(data, wdb2: true),     // WDB2
                0x31434457 => new Wdc1File(data),                 // WDC1
                0x33434457 => new Wdc3File(data, 3),              // WDC3
                0x34434457 => new Wdc3File(data, 4),              // WDC4
                0x35434457 => new Wdc3File(data, 5),              // WDC5
                _ => throw new NotSupportedException($"{Path.GetFileName(path)}: unsupported format '{System.Text.Encoding.ASCII.GetString(BitConverter.GetBytes(magic))}'")
            };
        }
        catch
        {
            data.Dispose();
            throw;
        }
    }

    /// <summary>Sign extends a raw value of the given bit width.</summary>
    internal static long SignExtend(ulong raw, int bits)
    {
        if (bits <= 0 || bits >= 64)
            return (long)raw;
        var shift = 64 - bits;
        return (long)(raw << shift) >> shift;
    }

    internal static ClientColumnType ColumnTypeOf(Structs.ColumnDefinition column, Structs.Definition field) => column.type switch
    {
        "float" => ClientColumnType.Float,
        "string" => ClientColumnType.String,
        "locstring" => ClientColumnType.LocString,
        _ => field.isSigned ? ClientColumnType.Int : ClientColumnType.UInt
    };
}
