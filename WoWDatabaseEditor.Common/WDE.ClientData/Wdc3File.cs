namespace WDE.ClientData;

/// <summary>
/// WDC3 / WDC4 / WDC5 (Shadowlands .. Retail): records split in sections (some encrypted - skipped when their data
/// is zero filled), bit packed fields, string offsets relative to the field's own position.
/// </summary>
internal sealed unsafe class Wdc3File : WdcFileBase
{
    private struct Section
    {
        public ulong TactKey;
        public long FileOffset;
        public int NumRecords;
        public int StringTableSize;
        public long OffsetRecordsEnd;
        public int IndexDataSize;
        public int ParentLookupDataSize;
        public int OffsetMapIdCount;
        public int CopyTableCount;

        // computed
        public int GlobalRecordBase;   // records of all previous sections (skipped ones included)
        public long StringPrefix;      // string table bytes of all previous sections
        public long StringTableStart;  // file offset of this section's string table
        public bool Skipped;
        public int PhysicalBase;       // index of this section's first record among the kept (not skipped) ones
    }

    private readonly int version;
    private readonly int totalRecordCount;
    private readonly Section[] sections;
    // kept sections ordered by PhysicalBase, for physical record -> section
    private int[] keptSections = Array.Empty<int>();

    public Wdc3File(MappedFile data, int version) : base(data)
    {
        this.version = version;
        long p = 4;
        if (version >= 5)
            p += 4 + 128; // schema version + schema string

        totalRecordCount = data.I32(p);
        fieldCount = data.I32(p + 4);
        recordSize = data.I32(p + 8);
        // string table size p+12, table hash p+16
        layoutHash = data.U32(p + 20);
        int minId = data.I32(p + 24);
        // max id p+28, locale p+32
        var flags = data.U16(p + 36);
        idFieldIndex = data.U16(p + 38);
        // total field count p+40, bitpacked offset p+44, lookup columns p+48
        int columnMetaSize = data.I32(p + 52);
        int commonDataSize = data.I32(p + 56);
        int palletDataSize = data.I32(p + 60);
        int sectionCount = data.I32(p + 64);
        p += 68;
        sparse = (flags & 0x1) != 0;
        bool secondaryKey = (flags & 0x2) != 0;

        sections = new Section[sectionCount];
        for (int i = 0; i < sectionCount; ++i, p += 40)
        {
            sections[i] = new Section
            {
                TactKey = data.U64(p),
                FileOffset = data.I32(p + 8),
                NumRecords = data.I32(p + 12),
                StringTableSize = data.I32(p + 16),
                OffsetRecordsEnd = data.I32(p + 20),
                IndexDataSize = data.I32(p + 24),
                ParentLookupDataSize = data.I32(p + 28),
                OffsetMapIdCount = data.I32(p + 32),
                CopyTableCount = data.I32(p + 36)
            };
        }

        fieldBits = new short[fieldCount];
        fieldOffsets = new ushort[fieldCount];
        for (int i = 0; i < fieldCount; ++i, p += 4)
        {
            fieldBits[i] = (short)data.U16(p);
            fieldOffsets[i] = data.U16(p + 2);
        }

        var afterAdditional = ReadColumnMeta(p, p + columnMetaSize);
        if (afterAdditional != p + columnMetaSize + palletDataSize + commonDataSize)
            throw new InvalidDataException("pallet/common data size mismatch");

        // records, ids, copies and relations of every section - written straight into exactly sized arrays
        int physicalCapacity = 0, copyCapacity = 0;
        bool anyRelation = false;
        foreach (var section in sections)
        {
            physicalCapacity += section.NumRecords;
            copyCapacity += section.CopyTableCount;
            anyRelation |= section.ParentLookupDataSize > 0;
        }
        ids = new int[physicalCapacity + copyCapacity];
        relation = anyRelation ? new int[physicalCapacity + copyCapacity] : null;
        if (sparse)
            sparseRecordOffsets = new long[physicalCapacity];
        var kept = new List<int>(sections.Length);
        // copy table entries {destination id, source id} - resolved once all records are known
        var copyEntries = copyCapacity > 0 ? new long[copyCapacity] : Array.Empty<long>();
        int copyEntryCount = 0;
        int physical = 0;
        int globalBase = 0;
        long stringPrefix = 0;

        for (int s = 0; s < sections.Length; ++s)
        {
            ref var section = ref sections[s];
            section.GlobalRecordBase = globalBase;
            section.StringPrefix = stringPrefix;
            section.StringTableStart = section.FileOffset + (long)section.NumRecords * recordSize;
            globalBase += section.NumRecords;
            stringPrefix += section.StringTableSize;

            long cursor = sparse ? section.OffsetRecordsEnd : section.StringTableStart + section.StringTableSize;
            long recordsBytes = sparse ? section.OffsetRecordsEnd - section.FileOffset : (long)section.NumRecords * recordSize;

            if (section.TactKey != 0 && IsZero(section.FileOffset, recordsBytes))
            {
                bool completelyZero;
                if (section.IndexDataSize > 0 || section.CopyTableCount > 0)
                    completelyZero = data.I32(cursor) == 0;
                else if (section.OffsetMapIdCount > 0)
                    completelyZero = data.U16(cursor + 4) == 0;
                else
                    completelyZero = true;
                if (completelyZero)
                {
                    section.Skipped = true;
                    continue;
                }
            }

            section.PhysicalBase = physical;
            kept.Add(s);

            // where this section's record ids are: index data, or (sparse) the trailing id list
            long idsAt = section.IndexDataSize > 0 ? cursor : -1;
            bool zeroIndex = idsAt >= 0 && IsZero(idsAt, section.IndexDataSize);
            cursor += section.IndexDataSize;

            for (int i = 0; i < section.CopyTableCount; ++i, cursor += 8)
            {
                var destination = data.I32(cursor);
                var source = data.I32(cursor + 4);
                if (destination != source)
                    copyEntries[copyEntryCount++] = ((long)destination << 32) | (uint)source;
            }

            // sparse: {uint offset, ushort size} per record - the records are contiguous, walked by size
            long sparseMap = -1;
            if (section.OffsetMapIdCount > 0)
            {
                sparseMap = cursor;
                cursor += section.OffsetMapIdCount * 6L;
            }

            if (section.OffsetMapIdCount > 0 && secondaryKey)
            {
                idsAt = cursor;
                zeroIndex = false;
                cursor += section.OffsetMapIdCount * 4L;
            }

            long referenceAt = -1;
            int referenceCount = 0;
            if (section.ParentLookupDataSize > 0)
            {
                referenceCount = data.I32(cursor);
                referenceAt = cursor + 12; // count, min id, max id, then {int id, int index}[]
                cursor += 12 + referenceCount * 8L;
            }

            if (section.OffsetMapIdCount > 0 && !secondaryKey)
            {
                idsAt = cursor;
                zeroIndex = false;
                cursor += section.OffsetMapIdCount * 4L;
            }

            int sectionStart = physical;
            long recordPosition = section.FileOffset;
            for (int i = 0; i < section.NumRecords; ++i, ++physical)
            {
                long offset;
                if (sparseMap >= 0)
                {
                    offset = recordPosition;
                    recordPosition += data.U16(sparseMap + i * 6L + 4);
                }
                else
                    offset = section.FileOffset + (long)i * recordSize;
                if (sparseRecordOffsets != null)
                    sparseRecordOffsets[physical] = offset;
                int id;
                if (zeroIndex)
                    id = minId + section.GlobalRecordBase + i; // zero filled index data
                else if (idsAt >= 0)
                    id = data.I32(idsAt + i * 4L);
                else
                    id = InlineId(offset, 0);
                ids[physical] = id;
            }

            if (referenceAt >= 0)
            {
                // secondary key tables key the relation by record id: one sorted (id -> record) copy of the section
                int[]? sectionIds = null, sectionRecords = null;
                if (secondaryKey)
                {
                    sectionIds = ids.AsSpan(sectionStart, physical - sectionStart).ToArray();
                    sectionRecords = new int[sectionIds.Length];
                    for (int r = 0; r < sectionRecords.Length; ++r)
                        sectionRecords[r] = sectionStart + r;
                    Array.Sort(sectionIds, sectionRecords);
                }
                for (int i = 0; i < referenceCount; ++i)
                {
                    int foreignId = data.I32(referenceAt + i * 8L);
                    int key = data.I32(referenceAt + i * 8L + 4);
                    if (!secondaryKey)
                    {
                        if (key >= 0 && key < section.NumRecords)
                            relation![sectionStart + key] = foreignId;
                    }
                    else
                    {
                        var found = Array.BinarySearch(sectionIds!, key);
                        if (found >= 0)
                            relation![sectionRecords![found]] = foreignId;
                    }
                }
            }
        }

        hasIdList = true;
        physicalCount = physical;
        keptSections = kept.ToArray();
        int next = physical;
        if (copyEntryCount > 0)
        {
            // source id -> record through a temporary lookup over the physical records
            var sortedIds = ids.AsSpan(0, physical).ToArray();
            var sortedRecords = new int[physical];
            for (int i = 0; i < physical; ++i)
                sortedRecords[i] = i;
            Array.Sort(sortedIds, sortedRecords);
            copySource = new int[copyEntryCount];
            for (int c = 0; c < copyEntryCount; ++c)
            {
                int newId = (int)(copyEntries[c] >> 32);
                int sourceId = (int)copyEntries[c];
                var found = Array.BinarySearch(sortedIds, sourceId);
                if (found < 0)
                    continue;
                int source = sortedRecords[found];
                copySource[next - physical] = source;
                ids[next] = newId;
                if (relation != null)
                    relation[next] = relation[source];
                next++;
            }
        }
        if (next != ids.Length)
        {
            Array.Resize(ref ids, next);
            if (relation != null)
                Array.Resize(ref relation, next);
        }
        if (sparseRecordOffsets != null && sparseRecordOffsets.Length != physical)
            Array.Resize(ref sparseRecordOffsets, physical);

        BuildIdLookup();
    }

    public override string Format => "WDC" + version;

    private unsafe bool IsZero(long offset, long length)
    {
        var span = new ReadOnlySpan<byte>(Data.Data + offset, (int)Math.Min(length, Data.Length - offset));
        return span.IndexOfAnyExcept((byte)0) < 0;
    }

    /// <summary>The kept section a physical record belongs to.</summary>
    private int SectionOfPhysical(int physical)
    {
        int lo = 0, hi = keptSections.Length - 1;
        while (lo < hi)
        {
            int mid = (lo + hi + 1) >>> 1;
            if (sections[keptSections[mid]].PhysicalBase <= physical) lo = mid;
            else hi = mid - 1;
        }
        return keptSections[lo];
    }

    protected override long FixedRecordOffset(int physical)
    {
        ref readonly var section = ref sections[SectionOfPhysical(physical)];
        return section.FileOffset + (long)(physical - section.PhysicalBase) * recordSize;
    }

    protected override long StringOffset(int record, long fieldBytePosition, uint value)
    {
        int physical = Physical(record);
        ref readonly var section = ref sections[SectionOfPhysical(physical)];
        long start = RecordStart(record);
        long globalIndex = section.GlobalRecordBase + (physical - section.PhysicalBase);
        // relative to the field's position in all records of all sections, followed by all string tables
        long stringOffset = (globalIndex - totalRecordCount) * recordSize + (fieldBytePosition - start) + value;
        for (int s = 0; s < sections.Length; ++s)
        {
            ref readonly var candidate = ref sections[s];
            if (stringOffset >= candidate.StringPrefix && stringOffset < candidate.StringPrefix + candidate.StringTableSize)
                return candidate.StringTableStart + (stringOffset - candidate.StringPrefix);
        }
        return -1;
    }
}
