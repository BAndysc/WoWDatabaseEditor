using System.Buffers.Binary;

namespace WDE.Casc.Internal;

/// <summary>
/// The keys the client itself knows: two of its tables, one with the names of keys and one with the keys, joined
/// by the number of the row. Read when a storage is opened, so the files encrypted with them can be read.
/// </summary>
internal static class ClientKeyTables
{
    private const uint TactKeyFile = 1302850;
    private const uint TactKeyLookupFile = 1302851;

    /// <summary>Adds the keys of the tables of the client to the keys of the storage. Returns how many it read.
    /// A storage without the tables, or with tables of a layout which is not known, gives none.</summary>
    public static int Load(CascStorage storage)
    {
        try
        {
            if (!storage.TryReadPooled(TactKeyLookupFile, out var lookupFile))
                return 0;
            using (lookupFile)
            {
                if (!storage.TryReadPooled(TactKeyFile, out var keyFile))
                    return 0;
                using (keyFile)
                {
                    var names = new Dictionary<uint, ulong>();
                    if (!ReadRows(lookupFile.Span, 8, (id, row) => names[id] = BinaryPrimitives.ReadUInt64LittleEndian(row)))
                        return 0;
                    var batch = new List<ulong>();
                    ReadRows(keyFile.Span, 16, (id, row) =>
                    {
                        if (!names.TryGetValue(id, out var name))
                            return;
                        ulong low = BinaryPrimitives.ReadUInt64LittleEndian(row);
                        ulong high = BinaryPrimitives.ReadUInt64LittleEndian(row.Slice(8));
                        // a key of zeros is a row whose key is not out yet
                        if ((low | high) == 0)
                            return;
                        batch.Add(name);
                        batch.Add(low);
                        batch.Add(high);
                    });
                    storage.Keys.AddKeys(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(batch));
                    return batch.Count / 3;
                }
            }
        }
        catch (CascException)
        {
            // the keys are a help, not a need: the storage opens without them
            return 0;
        }
    }

    internal delegate void RowAction(uint id, ReadOnlySpan<byte> row);

    /// <summary>Walks the rows of a client table whose rows are plain bytes of a known size, with the numbers of
    /// the rows in a list of their own (tables of the WDC3, WDC4 and WDC5 kinds). False for any other layout.</summary>
    internal static bool ReadRows(ReadOnlySpan<byte> file, int rowSize, RowAction action)
    {
        if (file.Length < 72)
            return false;
        uint magic = BinaryPrimitives.ReadUInt32LittleEndian(file);
        int header;
        if (magic == 0x35434457) // WDC5: a version and a name of 128 bytes come before the counts
            header = 4 + 4 + 128;
        else if (magic is 0x33434457 or 0x34434457) // WDC3, WDC4
            header = 4;
        else
            return false;
        if (file.Length < header + 68)
            return false;

        var counts = file.Slice(header);
        int recordSize = BinaryPrimitives.ReadInt32LittleEndian(counts.Slice(8));
        int flags = BinaryPrimitives.ReadUInt16LittleEndian(counts.Slice(36));
        int sectionCount = BinaryPrimitives.ReadInt32LittleEndian(counts.Slice(64));
        // rows of another size, or rows of varying size (flag 1), are not what is expected here
        if (recordSize != rowSize || (flags & 1) != 0 || sectionCount is < 0 or > 1024)
            return false;

        int sections = header + 68;
        if (file.Length < sections + (long)sectionCount * 40)
            return false;
        for (int i = 0; i < sectionCount; i++)
        {
            var section = file.Slice(sections + i * 40, 40);
            long offset = BinaryPrimitives.ReadUInt32LittleEndian(section.Slice(8));
            long recordCount = BinaryPrimitives.ReadUInt32LittleEndian(section.Slice(12));
            long stringsSize = BinaryPrimitives.ReadUInt32LittleEndian(section.Slice(16));
            long idListSize = BinaryPrimitives.ReadUInt32LittleEndian(section.Slice(24));
            long ids = offset + recordCount * rowSize + stringsSize;
            if (idListSize != recordCount * 4 || ids + idListSize > file.Length)
                return false;
            for (int r = 0; r < recordCount; r++)
            {
                uint id = BinaryPrimitives.ReadUInt32LittleEndian(file.Slice((int)ids + r * 4));
                action(id, file.Slice((int)(offset + r * rowSize), rowSize));
            }
        }
        return true;
    }
}
