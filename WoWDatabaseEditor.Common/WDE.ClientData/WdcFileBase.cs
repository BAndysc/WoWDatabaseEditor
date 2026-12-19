using System.Runtime.CompilerServices;
using DBDefsLib;

namespace WDE.ClientData;

internal enum WdcCompression : uint
{
    None = 0,
    Immediate = 1,
    Common = 2,
    Pallet = 3,
    PalletArray = 4,
    SignedImmediate = 5
}

internal struct WdcColumnMeta
{
    public ushort RecordOffsetBits;
    public ushort SizeBits;
    public uint AdditionalDataSize;
    public WdcCompression Compression;
    public uint Value1; // immediate/pallet: bit offset in the packed data | common: default value
    public uint Value2; // immediate/pallet: bit width
    public uint Value3; // immediate: flags | pallet array: cardinality
}

/// <summary>
/// The field decoding shared by WDC1 and WDC3..5: per column compression (bit packed, signed, pallet, pallet array,
/// common data), copy table rows, relationship ids and sparse (offset map) records with inline strings.
/// </summary>
internal abstract class WdcFileBase : ClientDataFile
{
    protected int recordSize;
    protected int fieldCount;
    protected ushort idFieldIndex;
    protected bool hasIdList;
    protected bool sparse;
    protected uint layoutHash;
    protected short[] fieldBits = Array.Empty<short>();   // per field: 32 - bits (from the field structure)
    protected ushort[] fieldOffsets = Array.Empty<ushort>(); // per field: byte offset (non-sparse records)
    protected WdcColumnMeta[] columnMeta = Array.Empty<WdcColumnMeta>();

    /// <summary>Per field: where its pallet / common data starts in the file (0 = none).</summary>
    protected long[] additionalDataOffset = Array.Empty<long>();

    // Records 0..physicalCount-1 are stored in the file; the rest are copy table rows reading their source's data.
    // Nothing else is kept per record: a fixed size record's offset follows from its section, only sparse records
    // (variable size) keep their offsets.
    protected int physicalCount;
    /// <summary>Per copy row (record - physicalCount): the physical record it copies.</summary>
    protected int[]? copySource;
    /// <summary>Per physical record of a sparse file: its file offset.</summary>
    protected long[]? sparseRecordOffsets;

    /// <summary>File offset of a physical record of a fixed record size file.</summary>
    protected abstract long FixedRecordOffset(int physical);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected int Physical(int record) => record < physicalCount ? record : copySource![record - physicalCount];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    protected long RecordStart(int record)
    {
        int physical = Physical(record);
        return sparseRecordOffsets != null ? sparseRecordOffsets[physical] : FixedRecordOffset(physical);
    }
    /// <summary>Per virtual record: relation id (0 = none), null when the file has no relationship data.</summary>
    protected int[]? relation;

    private bool[] stringFields = Array.Empty<bool>();
    // common data per column as two sorted arrays (id -> value), built on the column's first read
    private int[]?[]? commonIds;
    private uint[]?[]? commonValues;

    private protected WdcFileBase(MappedFile data) : base(data) { }

    public override uint LayoutHash => layoutHash;

    internal override int GetRelation(int record) => relation?[record] ?? 0;

    internal override ColumnLocation[] Bind(Structs.DBDefinition definition, Structs.VersionDefinitions version, int locStringSize)
    {
        var columns = new ColumnLocation[version.definitions.Length];
        stringFields = new bool[fieldCount];
        int physical = 0;
        for (int i = 0; i < columns.Length; ++i)
        {
            var field = version.definitions[i];
            var column = definition.columnDefinitions[field.name];
            var type = ColumnTypeOf(column, field);
            var location = new ColumnLocation
            {
                Type = type,
                ElementCount = Math.Max(1, field.arrLength),
                Bits = field.size == 0 ? 32 : field.size,
                Signed = field.isSigned
            };
            if (field.isNonInline)
            {
                location.Kind = field.isID ? ColumnKind.Id : ColumnKind.Relation;
                location.Field = -1;
            }
            else
            {
                if (physical >= fieldCount)
                    throw new InvalidDataException($"The .dbd definition has more inline columns than the file's {fieldCount} fields");
                location.Kind = field.isID ? ColumnKind.Id : ColumnKind.Field;
                location.Field = physical;
                if (type is ClientColumnType.String or ClientColumnType.LocString)
                    stringFields[physical] = true;
                physical++;
            }
            columns[i] = location;
        }

        if (physical != fieldCount)
            throw new InvalidDataException($"The .dbd definition has {physical} inline columns, the file has {fieldCount} fields");
        return columns;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private int FieldValueBits(int field)
    {
        var bits = 32 - fieldBits[field];
        return bits > 0 ? bits : (int)columnMeta[field].Value2;
    }

    /// <summary>Bit position of a field in a record (sparse records are walked field by field).</summary>
    private long FieldBitPosition(int record, int field)
    {
        long start = RecordStart(record);
        if (!sparse)
            return start * 8 + columnMeta[field].RecordOffsetBits;

        // sparse records are byte aligned, uncompressed, with strings inline
        long position = start;
        for (int f = 0; f < field; ++f)
        {
            int count = Math.Max(1, columnMeta[f].SizeBits / Math.Max(1, FieldValueBits(f)));
            if (stringFields[f])
            {
                for (int e = 0; e < count; ++e)
                    position += Data.CStringLength(position) + 1;
            }
            else
                position += (long)count * (FieldValueBits(f) / 8);
        }
        return position * 8;
    }

    internal override ulong ReadRaw(int record, in ColumnLocation column, int element)
    {
        if (column.Kind == ColumnKind.Relation)
            return (ulong)(uint)GetRelation(record);
        if (column.Kind == ColumnKind.Id && column.Field < 0)
            return (ulong)(uint)ids[record];

        int field = column.Field;
        ref readonly var meta = ref columnMeta[field];
        switch (meta.Compression)
        {
            case WdcCompression.None:
            {
                int bits = FieldValueBits(field);
                return Data.Bits(FieldBitPosition(record, field) + (long)element * bits, bits);
            }
            case WdcCompression.Immediate:
            {
                var value = Data.Bits(FieldBitPosition(record, field), (int)meta.Value2);
                // WDC1 marks signed bit packed columns with flag 0x1 (WDC2+ use SignedImmediate)
                return (meta.Value3 & 1) != 0 ? (ulong)SignExtend(value, (int)meta.Value2) : value;
            }
            case WdcCompression.SignedImmediate:
                return (ulong)SignExtend(Data.Bits(FieldBitPosition(record, field), (int)meta.Value2), (int)meta.Value2);
            case WdcCompression.Common:
                return CommonValue(field, ids[Physical(record)]) ?? meta.Value1;
            case WdcCompression.Pallet:
            {
                var index = Data.Bits(FieldBitPosition(record, field), (int)meta.Value2);
                return Data.U32(additionalDataOffset[field] + (long)index * 4);
            }
            case WdcCompression.PalletArray:
            {
                var index = (long)Data.Bits(FieldBitPosition(record, field), (int)meta.Value2);
                int cardinality = (int)meta.Value3;
                return Data.U32(additionalDataOffset[field] + (index * cardinality + element) * 4);
            }
        }
        throw new InvalidDataException($"Unsupported compression {meta.Compression}");
    }

    internal override long StringPosition(int record, in ColumnLocation column, int element, int locale)
    {
        if (sparse)
        {
            long position = FieldBitPosition(record, column.Field) / 8;
            for (int e = 0; e < element; ++e)
                position += Data.CStringLength(position) + 1;
            return position;
        }

        int field = column.Field;
        int bits = FieldValueBits(field);
        long bitPosition = FieldBitPosition(record, field) + (long)element * bits;
        var value = (uint)Data.Bits(bitPosition, bits);
        return value == 0 ? -1 : StringOffset(record, bitPosition / 8, value);
    }

    /// <summary>File offset of the string a (non zero) string field value points to - the format decides how it is relative.</summary>
    protected abstract long StringOffset(int record, long fieldBytePosition, uint value);

    private uint? CommonValue(int field, int id)
    {
        int[]? keys;
        uint[]? values;
        lock (this)
        {
            commonIds ??= new int[]?[fieldCount];
            commonValues ??= new uint[]?[fieldCount];
            keys = commonIds[field];
            values = commonValues[field];
            if (keys == null)
            {
                // {int id, uint value}[]
                long start = additionalDataOffset[field];
                int count = (int)(columnMeta[field].AdditionalDataSize / 8);
                keys = new int[count];
                values = new uint[count];
                for (int i = 0; i < count; ++i)
                {
                    keys[i] = Data.I32(start + i * 8L);
                    values[i] = Data.U32(start + i * 8L + 4);
                }
                Array.Sort(keys, values);
                commonValues[field] = values;
                commonIds[field] = keys;
            }
        }
        var found = Array.BinarySearch(keys, id);
        return found >= 0 ? values![found] : null;
    }

    /// <summary>Reads the column metadata block (24 bytes per field) and computes where each field's pallet/common data starts.</summary>
    protected long ReadColumnMeta(long position, long palletStart)
    {
        columnMeta = new WdcColumnMeta[fieldCount];
        for (int i = 0; i < fieldCount; ++i)
        {
            long p = position + i * 24L;
            columnMeta[i] = new WdcColumnMeta
            {
                RecordOffsetBits = Data.U16(p),
                SizeBits = Data.U16(p + 2),
                AdditionalDataSize = Data.U32(p + 4),
                Compression = (WdcCompression)Data.U32(p + 8),
                Value1 = Data.U32(p + 12),
                Value2 = Data.U32(p + 16),
                Value3 = Data.U32(p + 20)
            };
        }

        // pallet data of all pallet columns, then the common data of all common columns
        additionalDataOffset = new long[fieldCount];
        long cursor = palletStart;
        for (int i = 0; i < fieldCount; ++i)
        {
            if (columnMeta[i].Compression is WdcCompression.Pallet or WdcCompression.PalletArray)
            {
                additionalDataOffset[i] = cursor;
                cursor += columnMeta[i].AdditionalDataSize;
            }
        }
        for (int i = 0; i < fieldCount; ++i)
        {
            if (columnMeta[i].Compression == WdcCompression.Common)
            {
                additionalDataOffset[i] = cursor;
                cursor += columnMeta[i].AdditionalDataSize;
            }
        }
        return cursor;
    }

    /// <summary>Id of a record whose id is stored inline (no id list).</summary>
    protected int InlineId(long recordFileOffset, int id)
    {
        int field = idFieldIndex;
        ref readonly var meta = ref columnMeta[field];
        long bitPosition = recordFileOffset * 8 + meta.RecordOffsetBits;
        return meta.Compression switch
        {
            WdcCompression.None => (int)Data.Bits(bitPosition, FieldValueBits(field)),
            WdcCompression.Immediate or WdcCompression.SignedImmediate => (int)Data.Bits(bitPosition, (int)meta.Value2),
            WdcCompression.Pallet => (int)Data.U32(additionalDataOffset[field] + (long)Data.Bits(bitPosition, (int)meta.Value2) * 4),
            _ => id
        };
    }
}
