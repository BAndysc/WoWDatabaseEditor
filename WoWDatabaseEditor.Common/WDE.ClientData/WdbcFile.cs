using DBDefsLib;

namespace WDE.ClientData;

/// <summary>WDBC (Classic .. MoP .dbc) and WDB2 (Cata/MoP .db2): fixed size records, every field at a fixed byte offset.</summary>
internal sealed unsafe class WdbcFile : ClientDataFile
{
    private readonly long recordsStart;
    private readonly bool wdb2;
    private readonly int recordCount;
    private readonly int fieldCount;
    private readonly int recordSize;
    private readonly long stringBlock;
    private int idOffset = -1;

    public WdbcFile(MappedFile data, bool wdb2 = false) : base(data)
    {
        this.wdb2 = wdb2;
        recordCount = data.I32(4);
        fieldCount = data.I32(8);
        recordSize = data.I32(12);
        recordsStart = 20;
        if (wdb2)
        {
            // table hash, build, timestamp; from build 12880 an extended header + (max - min + 1) * (index u32 + string length u16)
            recordsStart = 32;
            if (data.U32(24) > 12880)
            {
                int minId = data.I32(32), maxId = data.I32(36);
                recordsStart = 48;
                if (maxId > 0)
                    recordsStart += (long)(maxId - minId + 1) * 6;
            }
        }
        stringBlock = recordsStart + (long)recordCount * recordSize;
        if (stringBlock + data.I32(16) > data.Length)
            throw new InvalidDataException("WDBC file is truncated");
    }

    public override string Format => wdb2 ? "WDB2" : "WDBC";
    public override uint LayoutHash => 0;
    public int FieldCount => fieldCount;
    public int RecordSize => recordSize;

    internal override ColumnLocation[] Bind(Structs.DBDefinition definition, Structs.VersionDefinitions version, int locStringSize)
    {
        var columns = new ColumnLocation[version.definitions.Length];
        int offset = 0;
        for (int i = 0; i < columns.Length; ++i)
        {
            var field = version.definitions[i];
            var column = definition.columnDefinitions[field.name];
            var type = ColumnTypeOf(column, field);
            int elementBytes = type switch
            {
                ClientColumnType.Float => 4,
                ClientColumnType.String => 4,
                // pre-Cataclysm: one offset per locale + a flags field
                ClientColumnType.LocString => locStringSize > 1 ? (locStringSize + 1) * 4 : 4,
                _ => field.size == 0 ? 4 : field.size / 8
            };
            int count = Math.Max(1, field.arrLength);
            columns[i] = new ColumnLocation
            {
                Kind = ColumnKind.Field,
                Type = type,
                Field = offset,
                ElementBytes = elementBytes,
                ElementCount = count,
                Bits = field.size == 0 ? 32 : field.size,
                Signed = field.isSigned
            };
            if (field.isID)
                idOffset = offset;
            offset += elementBytes * count;
        }

        if (offset != recordSize)
            throw new InvalidDataException($"The .dbd definition is {offset} bytes per record, the file has {recordSize}");

        // a table without an id column (gt*, ItemClass...) is keyed by the record index
        ids = new int[recordCount];
        for (int r = 0; r < recordCount; ++r)
            ids[r] = idOffset < 0 ? r : Data.I32(recordsStart + (long)r * recordSize + idOffset);
        BuildIdLookup();
        return columns;
    }

    internal override ulong ReadRaw(int record, in ColumnLocation column, int element)
    {
        long position = recordsStart + (long)record * recordSize + column.Field + (long)element * column.ElementBytes;
        return column.ElementBytes switch
        {
            1 => Data.Data[position],
            2 => Data.U16(position),
            8 => Data.U64(position),
            _ => Data.U32(position)
        };
    }

    internal override long StringPosition(int record, in ColumnLocation column, int element, int locale)
    {
        long position = recordsStart + (long)record * recordSize + column.Field + (long)element * column.ElementBytes;
        uint offset;
        if (column.Type == ClientColumnType.LocString && column.ElementBytes > 4)
        {
            int locales = column.ElementBytes / 4 - 1;
            offset = Data.U32(position + Math.Clamp(locale, 0, locales - 1) * 4L);
            // the wanted locale is empty: the first filled one (a client of another locale)
            for (int i = 0; i < locales && offset == 0; ++i)
                offset = Data.U32(position + i * 4L);
        }
        else
            offset = Data.U32(position);
        return offset == 0 ? -1 : stringBlock + offset;
    }
}
