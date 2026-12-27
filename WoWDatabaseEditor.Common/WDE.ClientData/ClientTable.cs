using System.Runtime.CompilerServices;
using DBDefsLib;

namespace WDE.ClientData;

/// <summary>A column of a table, resolved once by name - pass it to the <see cref="ClientRow"/> getters.</summary>
public readonly struct ClientColumn
{
    internal readonly int Index;
    public readonly string Name;
    public readonly ClientColumnType Type;
    public readonly int ArrayLength;
    /// <summary>Table the column references (from the .dbd), e.g. SpellEffect.SpellID -> Spell</summary>
    public readonly string? ForeignTable;

    internal ClientColumn(int index, string name, ClientColumnType type, int arrayLength, string? foreignTable)
    {
        Index = index;
        Name = name;
        Type = type;
        ArrayLength = arrayLength;
        ForeignTable = foreignTable;
    }

    public bool IsValid => Name != null;
    public override string ToString() => Name;
}

/// <summary>One record of a table: a handle (table + record index), the values are decoded when read.</summary>
public readonly struct ClientRow
{
    public readonly ClientTable Table;
    public readonly int Record;

    internal ClientRow(ClientTable table, int record)
    {
        Table = table;
        Record = record;
    }

    public bool IsValid => Table != null;
    public int Id => Table.File.GetId(Record);

    public long GetLong(in ClientColumn column, int element = 0) => Table.ReadLong(Record, column, element);
    public int GetInt(in ClientColumn column, int element = 0) => (int)Table.ReadLong(Record, column, element);
    public uint GetUInt(in ClientColumn column, int element = 0) => (uint)Table.ReadLong(Record, column, element);
    public ulong GetULong(in ClientColumn column, int element = 0) => (ulong)Table.ReadLong(Record, column, element);
    public float GetFloat(in ClientColumn column, int element = 0) => Table.ReadFloat(Record, column, element);
    public string GetString(in ClientColumn column, int element = 0) => Table.ReadString(Record, column, element);

    /// <summary>The string's UTF-8 bytes straight from the mapped file - no allocation; valid while the table is open.</summary>
    public ReadOnlySpan<byte> GetUtf8(scoped in ClientColumn column, int element = 0) => Table.ReadUtf8(Record, column, element);

    /// <summary>Case-insensitive "contains" on a string column without allocating (for searching).</summary>
    public bool StringContains(in ClientColumn column, ReadOnlySpan<char> text, int element = 0)
    {
        var utf8 = GetUtf8(column, element);
        if (text.IsEmpty)
            return true;
        if (utf8.Length < text.Length)
            return false;
        Span<char> buffer = utf8.Length <= 512 ? stackalloc char[utf8.Length] : new char[utf8.Length];
        int written = System.Text.Encoding.UTF8.GetChars(utf8, buffer);
        return buffer.Slice(0, written).Contains(text, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Any column as an object: long, float or string (for generic views).</summary>
    public object GetValue(in ClientColumn column, int element = 0) => column.Type switch
    {
        ClientColumnType.Float => GetFloat(column, element),
        ClientColumnType.String or ClientColumnType.LocString => GetString(column, element),
        _ => GetLong(column, element)
    };
}

/// <summary>
/// A client table: a <see cref="ClientDataFile"/> bound to its .dbd definition. Rows are looked up by id; columns
/// by name; foreign key indexes (rows by a column's value) are built on first use.
/// </summary>
public sealed class ClientTable : IDisposable
{
    public readonly string Name;
    public readonly ClientDataFile File;
    private readonly ColumnLocation[] locations;
    private readonly ClientColumn[] columns;
    private readonly Dictionary<string, int> columnByName;
    private readonly int locale;
    private readonly Dictionary<int, ClientIndex> indexes = new();

    internal ClientTable(string name, ClientDataFile file, Structs.DBDefinition definition, Structs.VersionDefinitions version, int locStringSize, int locale)
    {
        Name = name;
        File = file;
        this.locale = locale;
        locations = file.Bind(definition, version, locStringSize);
        columns = new ClientColumn[locations.Length];
        columnByName = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < locations.Length; ++i)
        {
            var field = version.definitions[i];
            var columnDefinition = definition.columnDefinitions[field.name];
            columns[i] = new ClientColumn(i, field.name, locations[i].Type, Math.Max(1, field.arrLength),
                string.IsNullOrEmpty(columnDefinition.foreignTable) ? null : columnDefinition.foreignTable);
            columnByName.TryAdd(field.name, i);
        }
    }

    /// <summary>A table out of a file which is already in memory (read from an archive of the game), bound to its
    /// definition by the layout which the file says it has. Throws when the definition doesn't know the layout.</summary>
    public static ClientTable Open(string name, byte[] content, Stream dbd)
    {
        var file = ClientDataFile.Open(content, name);
        try
        {
            var definition = new DBDefsLib.DBDReader().Read(dbd, false);
            Structs.VersionDefinitions? version = null;
            if (file.LayoutHash != 0)
                DBDefsLib.Utils.GetVersionDefinitionByLayoutHash(definition, file.LayoutHash.ToString("X8"), out version);
            if (version == null)
                throw new InvalidDataException($"no definition of {name} for layout {file.LayoutHash:X8}");
            return new ClientTable(name, file, definition, version.Value, 1, 0);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    public int Count => File.RecordCount;
    public IReadOnlyList<ClientColumn> Columns => columns;

    public bool TryGetColumn(string name, out ClientColumn column)
    {
        if (columnByName.TryGetValue(name, out var index))
        {
            column = columns[index];
            return true;
        }
        column = default;
        return false;
    }

    public ClientColumn Column(string name) => TryGetColumn(name, out var column)
        ? column
        : throw new KeyNotFoundException($"{Name} has no column '{name}' in this build");

    public bool TryGetRow(int id, out ClientRow row)
    {
        if (File.TryGetRecord(id, out var record))
        {
            row = new ClientRow(this, record);
            return true;
        }
        row = default;
        return false;
    }

    public ClientRow RowAt(int record) => new(this, record);

    /// <summary>All rows in file order - a struct enumerable, no allocation.</summary>
    public RowRange Rows() => new(this);

    public readonly struct RowRange
    {
        private readonly ClientTable table;
        internal RowRange(ClientTable table) => this.table = table;
        public int Count => table.Count;
        public Enumerator GetEnumerator() => new(table);

        public struct Enumerator
        {
            private readonly ClientTable table;
            private int index;
            internal Enumerator(ClientTable table) { this.table = table; index = -1; }
            public bool MoveNext() => ++index < table.Count;
            public ClientRow Current => new(table, index);
        }
    }

    /// <summary>Rows by the value of a column (e.g. SpellEffect by SpellID), built once, kept for the table's life.</summary>
    public ClientIndex Index(in ClientColumn column)
    {
        lock (indexes)
        {
            if (!indexes.TryGetValue(column.Index, out var index))
            {
                index = new ClientIndex(this, column);
                indexes[column.Index] = index;
            }
            return index;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal long ReadLong(int record, in ClientColumn column, int element)
    {
        ref readonly var location = ref locations[column.Index];
        if ((uint)element >= (uint)location.ElementCount)
            return 0;
        var raw = File.ReadRaw(record, location, element);
        if (location.Type == ClientColumnType.Float)
            return (long)BitConverter.Int32BitsToSingle((int)raw);
        return Narrow(raw, location);
    }

    /// <summary>The value as the .dbd declares it: a file may store a u8 / i16 column in more bits (pallets, wider
    /// fields), the client reads only the declared size - truncate, then sign extend from it.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static long Narrow(ulong raw, in ColumnLocation location)
    {
        int bits = location.Bits;
        if (bits < 64)
            raw &= (1UL << bits) - 1;
        return location.Signed ? ClientDataFile.SignExtend(raw, bits) : (long)raw;
    }

    internal float ReadFloat(int record, in ClientColumn column, int element)
    {
        ref readonly var location = ref locations[column.Index];
        if ((uint)element >= (uint)location.ElementCount)
            return 0;
        var raw = File.ReadRaw(record, location, element);
        return location.Type == ClientColumnType.Float
            ? BitConverter.Int32BitsToSingle((int)raw)
            : Narrow(raw, location);
    }

    internal string ReadString(int record, in ClientColumn column, int element)
    {
        ref readonly var location = ref locations[column.Index];
        if (location.Type is not (ClientColumnType.String or ClientColumnType.LocString))
            return ReadLong(record, column, element).ToString();
        if ((uint)element >= (uint)location.ElementCount)
            return "";
        return File.ReadString(record, location, element, locale);
    }

    internal ReadOnlySpan<byte> ReadUtf8(int record, scoped in ClientColumn column, int element)
    {
        ref readonly var location = ref locations[column.Index];
        if (location.Type is not (ClientColumnType.String or ClientColumnType.LocString) || (uint)element >= (uint)location.ElementCount)
            return ReadOnlySpan<byte>.Empty;
        return File.ReadStringUtf8(record, location, element, locale);
    }

    public void Dispose() => File.Dispose();
}

/// <summary>Rows of a table grouped by one column's value: two sorted arrays, binary searched. Keys are stored as
/// 32 bit when every value fits (ids, foreign keys), else 64 bit.</summary>
public sealed class ClientIndex
{
    private readonly ClientTable table;
    private readonly int[]? keys32;
    private readonly long[]? keys64;
    private readonly int[] records;

    internal ClientIndex(ClientTable table, in ClientColumn column)
    {
        this.table = table;
        int count = table.Count;
        records = new int[count];
        for (int i = 0; i < count; ++i)
            records[i] = i;

        bool fits = true;
        var narrow = new int[count];
        for (int i = 0; i < count; ++i)
        {
            long value = table.ReadLong(i, column, 0);
            if (value < int.MinValue || value > int.MaxValue)
            {
                fits = false;
                break;
            }
            narrow[i] = (int)value;
        }

        if (fits)
        {
            keys32 = narrow;
            Array.Sort(keys32, records);
        }
        else
        {
            keys64 = new long[count];
            for (int i = 0; i < count; ++i)
                keys64[i] = table.ReadLong(i, column, 0);
            Array.Sort(keys64, records);
        }
    }

    /// <summary>Rows whose column equals the value, in file order.</summary>
    public RowList Get(long value)
    {
        int first, last;
        if (keys32 != null)
        {
            if (value < int.MinValue || value > int.MaxValue)
                return new RowList(table, records, 0, 0);
            var key = (int)value;
            first = LowerBound(keys32, key);
            last = first;
            while (last < keys32.Length && keys32[last] == key)
                last++;
        }
        else
        {
            first = LowerBound(keys64!, value);
            last = first;
            while (last < keys64!.Length && keys64[last] == value)
                last++;
        }
        return new RowList(table, records, first, last - first);
    }

    private static int LowerBound<T>(T[] keys, T value) where T : IComparable<T>
    {
        int lo = 0, hi = keys.Length;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (keys[mid].CompareTo(value) < 0) lo = mid + 1;
            else hi = mid;
        }
        return lo;
    }

    /// <summary>A slice of the index - no allocation; enumerate or index it.</summary>
    public readonly struct RowList
    {
        private readonly ClientTable table;
        private readonly int[] records;
        private readonly int start;
        public readonly int Count;

        internal RowList(ClientTable table, int[] records, int start, int count)
        {
            this.table = table;
            this.records = records;
            this.start = start;
            Count = count;
        }

        public ClientRow this[int i] => new(table, records[start + i]);

        public Enumerator GetEnumerator() => new(this);

        public struct Enumerator
        {
            private readonly RowList list;
            private int index;
            internal Enumerator(RowList list) { this.list = list; index = -1; }
            public bool MoveNext() => ++index < list.Count;
            public ClientRow Current => list[index];
        }
    }
}
