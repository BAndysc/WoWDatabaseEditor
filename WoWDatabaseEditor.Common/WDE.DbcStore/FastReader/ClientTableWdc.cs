using System.Collections;
using System.Collections.Generic;
using WDE.ClientData;
using WDE.Common.DBC;

namespace WDE.DbcStore.FastReader;

/// <summary>
/// A table of a newer client read in place: nothing is made for a row, a value is taken out of the bytes of the
/// file when it is asked for. The other way (an object for every row, a field for every column) makes more than a
/// gigabyte of them for the tables which the 3D view opens.
/// </summary>
public sealed class ClientTableWdc : IWDC
{
    private readonly ClientTable table;

    // The rows are given by rising id, as the other reader gives them: who keeps the first or the last of a few
    // rows gets the same one from both. Null when the file has them in that order already.
    private readonly int[]? order;

    public ClientTableWdc(ClientTable table)
    {
        this.table = table;
        int count = table.Count;
        bool rising = true;
        for (int i = 1; i < count && rising; ++i)
            rising = table.RowAt(i).Id >= table.RowAt(i - 1).Id;
        if (rising)
            return;
        var ids = new int[count];
        order = new int[count];
        for (int i = 0; i < count; ++i)
        {
            ids[i] = table.RowAt(i).Id;
            order[i] = i;
        }
        System.Array.Sort(ids, order);
    }

    // the table holds the bytes of the file in place
    ~ClientTableWdc() => table.Dispose();

    public uint RecordCount => (uint)table.Count;

    public IEnumerator<IWdcIterator> GetEnumerator()
    {
        // one row object for the whole table: who goes through the rows looks at one at a time
        var row = new Row(table);
        for (int i = 0; i < table.Count; ++i)
        {
            row.Record = order != null ? order[i] : i;
            yield return row;
        }
    }

    IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

    private sealed class Row : IWdcIterator
    {
        private readonly ClientTable table;
        public int Record;

        public Row(ClientTable table)
        {
            this.table = table;
        }

        private ClientRow Current => table.RowAt(Record);

        // The columns which were asked for. Who reads a table asks for the same few names for every row, and with
        // the very same strings: they are found by what they are, not by what they say.
        private readonly (string Name, ClientColumn Column)[] known = new (string, ClientColumn)[24];
        private int knownCount;

        private ref readonly ClientColumn Column(string field)
        {
            for (int i = 0; i < knownCount; ++i)
            {
                if (ReferenceEquals(known[i].Name, field))
                    return ref known[i].Column;
            }
            int slot = knownCount < known.Length ? knownCount++ : known.Length - 1;
            known[slot] = (field, table.Column(field));
            return ref known[slot].Column;
        }

        public int Id => Current.Id;
        public bool HasField(string field) => table.TryGetColumn(field, out _);
        public byte GetByte(string field) => (byte)Current.GetLong(Column(field));
        public byte GetByte(string field, int arrayIndex) => (byte)Current.GetLong(Column(field), arrayIndex);
        public sbyte GetSByte(string field) => (sbyte)Current.GetLong(Column(field));
        public sbyte GetSByte(string field, int arrayIndex) => (sbyte)Current.GetLong(Column(field), arrayIndex);
        public int GetInt(string field) => (int)Current.GetLong(Column(field));
        public int GetInt(string field, int arrayIndex) => (int)Current.GetLong(Column(field), arrayIndex);
        public uint GetUInt(string field) => (uint)Current.GetLong(Column(field));
        public uint GetUInt(string field, int arrayIndex) => (uint)Current.GetLong(Column(field), arrayIndex);
        public short GetShort(string field) => (short)Current.GetLong(Column(field));
        public short GetShort(string field, int arrayIndex) => (short)Current.GetLong(Column(field), arrayIndex);
        public ushort GetUShort(string field) => (ushort)Current.GetLong(Column(field));
        public ushort GetUShort(string field, int arrayIndex) => (ushort)Current.GetLong(Column(field), arrayIndex);
        public string GetString(string field) => Current.GetString(Column(field)) ?? "";
        public string GetString(string field, int arrayIndex) => Current.GetString(Column(field), arrayIndex) ?? "";
        public float GetFloat(string field) => Current.GetFloat(Column(field));
        public float GetFloat(string field, int arrayIndex) => Current.GetFloat(Column(field), arrayIndex);
    }
}
