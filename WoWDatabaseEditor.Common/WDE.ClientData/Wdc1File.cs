namespace WDE.ClientData;

/// <summary>WDC1 (Legion 7.3.5): one block of records (or an offset map), string offsets absolute in the string table.</summary>
internal sealed class Wdc1File : WdcFileBase
{
    private const int HeaderSize = 84;
    private readonly long stringTableStart;
    private readonly long recordsStart;

    public Wdc1File(MappedFile data) : base(data)
    {
        int recordCount = data.I32(4);
        fieldCount = data.I32(8);
        recordSize = data.I32(12);
        int stringTableSize = data.I32(16);
        layoutHash = data.U32(24);
        int minId = data.I32(28);
        int maxId = data.I32(32);
        int copyTableSize = data.I32(40);
        var flags = data.U16(44);
        idFieldIndex = data.U16(46);
        int totalFieldCount = data.I32(48);
        // bitpacked data offset 52, lookup column count 56
        int offsetMapOffset = data.I32(60);
        int idListSize = data.I32(64);
        int fieldStorageInfoSize = data.I32(68);
        int commonDataSize = data.I32(72);
        int palletDataSize = data.I32(76);
        int relationshipDataSize = data.I32(80);
        sparse = (flags & 0x1) != 0;

        long p = HeaderSize;
        fieldBits = new short[fieldCount];
        fieldOffsets = new ushort[fieldCount];
        for (int i = 0; i < totalFieldCount; ++i, p += 4)
        {
            if (i >= fieldCount)
                continue;
            fieldBits[i] = (short)data.U16(p);
            fieldOffsets[i] = data.U16(p + 2);
        }

        recordsStart = p;
        long[] physicalOffsets;
        int[]? implicitIds = null;
        if (sparse)
        {
            // {uint offset, ushort size} for every id in min..max - records with size 0 do not exist
            long mapStart = offsetMapOffset;
            int entries = maxId - minId + 1;
            int present = 0;
            for (int i = 0; i < entries; ++i)
                if (data.U32(mapStart + i * 6L) != 0 && data.U16(mapStart + i * 6L + 4) != 0)
                    present++;
            physicalOffsets = new long[present];
            implicitIds = new int[present];
            for (int i = 0, n = 0; i < entries; ++i)
            {
                var offset = data.U32(mapStart + i * 6L);
                if (offset == 0 || data.U16(mapStart + i * 6L + 4) == 0)
                    continue;
                physicalOffsets[n] = offset;
                implicitIds[n++] = minId + i;
            }
            p = mapStart + entries * 6L;
            stringTableStart = 0;
        }
        else
        {
            physicalOffsets = new long[recordCount];
            for (int i = 0; i < recordCount; ++i)
                physicalOffsets[i] = recordsStart + (long)i * recordSize;
            p = recordsStart + (long)recordCount * recordSize;
            stringTableStart = p;
            p += stringTableSize;
        }

        long idListStart = p;
        p += idListSize;
        long copyStart = p;
        p += copyTableSize;
        long metaStart = p;
        p += fieldStorageInfoSize;
        var afterAdditional = ReadColumnMeta(metaStart, p);
        if (afterAdditional != p + palletDataSize + commonDataSize)
            throw new InvalidDataException("pallet/common data size mismatch");
        p = afterAdditional;

        int physicalCount = physicalOffsets.Length;
        var recordIds = new int[physicalCount];
        hasIdList = idListSize > 0;
        for (int i = 0; i < physicalCount; ++i)
        {
            // sparse records follow the offset map's id order - their ids are the map's, not the id list's
            if (implicitIds != null)
                recordIds[i] = implicitIds[i];
            else if (hasIdList && i * 4L < idListSize)
                recordIds[i] = data.I32(idListStart + i * 4L);
            else
                recordIds[i] = InlineId(physicalOffsets[i], 0);
        }

        int[]? relations = null;
        if (relationshipDataSize > 0)
        {
            int count = data.I32(p);
            relations = new int[physicalCount];
            for (int i = 0; i < count; ++i)
            {
                long entry = p + 12 + i * 8L;
                var recordIndex = data.I32(entry + 4);
                if (recordIndex >= 0 && recordIndex < physicalCount)
                    relations[recordIndex] = data.I32(entry);
            }
        }

        // copy table: {int newId, int sourceId} - copies are extra records reading their source's data
        int copyCount = copyTableSize / 8;
        this.physicalCount = physicalCount;
        if (sparse)
            sparseRecordOffsets = physicalOffsets;
        ids = new int[physicalCount + copyCount];
        relation = relations != null ? new int[physicalCount + copyCount] : null;
        Array.Copy(recordIds, ids, physicalCount);
        if (relations != null)
            Array.Copy(relations, relation!, physicalCount);

        int next = physicalCount;
        if (copyCount > 0)
        {
            var sortedIds = (int[])recordIds.Clone();
            var sortedRecords = new int[physicalCount];
            for (int i = 0; i < physicalCount; ++i)
                sortedRecords[i] = i;
            Array.Sort(sortedIds, sortedRecords);
            copySource = new int[copyCount];
            for (int i = 0; i < copyCount; ++i)
            {
                var newId = data.I32(copyStart + i * 8L);
                var sourceId = data.I32(copyStart + i * 8L + 4);
                var found = Array.BinarySearch(sortedIds, sourceId);
                if (found < 0)
                    continue;
                int source = sortedRecords[found];
                copySource[next - physicalCount] = source;
                ids[next] = newId;
                if (relation != null)
                    relation[next] = relations![source];
                next++;
            }
        }
        if (next != ids.Length)
        {
            Array.Resize(ref ids, next);
            if (relation != null)
                Array.Resize(ref relation, next);
        }
        BuildIdLookup();
    }

    public override string Format => "WDC1";

    protected override long FixedRecordOffset(int physical) => recordsStart + (long)physical * recordSize;

    protected override long StringOffset(int record, long fieldBytePosition, uint value) => stringTableStart + value;
}
