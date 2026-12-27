using System;
using System.Collections;
using System.Collections.Generic;
using NUnit.Framework;
using WDE.Common.DBC;
using WDE.MpqReader.DBC;

namespace WDE.MapSpawns.Test;

/// <summary>The tables of the newer clients which say what a character wears and which file of it is for whom.</summary>
public class LegionCharacterTablesTests
{
    private sealed class Row : IWdcIterator
    {
        private readonly Dictionary<string, object> values = new();

        public Row(int id, params (string Field, object Value)[] fields)
        {
            Id = id;
            foreach (var (field, value) in fields)
                values[field] = value;
        }

        public int Id { get; }
        private object Get(string field, int index = 0) => values.TryGetValue(field, out var value) ? value is Array array ? array.GetValue(index)! : value : 0;
        public byte GetByte(string field) => Convert.ToByte(Get(field));
        public byte GetByte(string field, int arrayIndex) => Convert.ToByte(Get(field, arrayIndex));
        public sbyte GetSByte(string field) => Convert.ToSByte(Get(field));
        public sbyte GetSByte(string field, int arrayIndex) => Convert.ToSByte(Get(field, arrayIndex));
        public int GetInt(string field) => Convert.ToInt32(Get(field));
        public int GetInt(string field, int arrayIndex) => Convert.ToInt32(Get(field, arrayIndex));
        public uint GetUInt(string field) => Convert.ToUInt32(Get(field));
        public uint GetUInt(string field, int arrayIndex) => Convert.ToUInt32(Get(field, arrayIndex));
        public short GetShort(string field) => Convert.ToInt16(Get(field));
        public short GetShort(string field, int arrayIndex) => Convert.ToInt16(Get(field, arrayIndex));
        public ushort GetUShort(string field) => Convert.ToUInt16(Get(field));
        public ushort GetUShort(string field, int arrayIndex) => Convert.ToUInt16(Get(field, arrayIndex));
        public string GetString(string field) => Convert.ToString(Get(field))!;
        public string GetString(string field, int arrayIndex) => Convert.ToString(Get(field, arrayIndex))!;
        public float GetFloat(string field) => Convert.ToSingle(Get(field));
        public float GetFloat(string field, int arrayIndex) => Convert.ToSingle(Get(field, arrayIndex));
    }

    private sealed class Table : IWDC
    {
        private readonly Row[] rows;
        public Table(params Row[] rows) => this.rows = rows;
        public uint RecordCount => (uint)rows.Length;
        public IEnumerator<IWdcIterator> GetEnumerator() => ((IEnumerable<IWdcIterator>)rows).GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }

    private static Row Model(int file, int resource) => new(file, ("ModelResourcesID", resource));
    private static Row For(int file, int sex, int race, int position = -1) => new(file, ("GenderIndex", sex), ("RaceID", race), ("PositionIndex", position));

    [Test]
    public void Helm_TheFileOfTheRaceAndTheSex()
    {
        var store = new ItemModelFileStore(
            new Table(Model(100, 7), Model(101, 7), Model(102, 7), Model(103, 7), Model(200, 8)),
            new Table(For(100, 0, 1), For(101, 1, 1), For(102, 0, 10), For(103, 1, 10)));

        Assert.AreEqual(100, store.GetFile(7, 1, 0, -1));
        Assert.AreEqual(101, store.GetFile(7, 1, 1, -1));
        Assert.AreEqual(103, store.GetFile(7, 10, 1, -1));
        // a race for which there is none: nothing to say, the one who asks keeps what it has
        Assert.AreEqual(0, store.GetFile(7, 4, 0, -1));
        // a model with one file for everybody is not in the table of who a file is for
        Assert.AreEqual(0, store.GetFile(8, 1, 0, -1));
        Assert.AreEqual(0, store.GetFile(9, 1, 0, -1));
    }

    [Test]
    public void Shoulder_TheFileOfTheSide()
    {
        var store = new ItemModelFileStore(
            new Table(Model(300, 9), Model(301, 9)),
            new Table(For(300, 2, 0, 0), For(301, 2, 0, 1)));

        Assert.AreEqual(300, store.GetFile(9, 0, 0, 0));
        Assert.AreEqual(301, store.GetFile(9, 0, 0, 1));
        Assert.AreEqual(301, store.GetFile(9, 0, 1, 1)); // a sex of 2 is for both
    }

    [Test]
    public void ItemTextures_OneForEachSex()
    {
        var store = new ItemComponentTextureStore(
            // ItemDisplayInfoMaterialRes: display 50 paints the upper torso (3) with material 9 and the foot (7) with 10
            new Table(new Row(1, ("ComponentSection", 3), ("MaterialResourcesID", 9), ("ItemDisplayInfoID", 50)),
                new Row(2, ("ComponentSection", 7), ("MaterialResourcesID", 10), ("ItemDisplayInfoID", 50))),
            // TextureFileData: the files of the materials
            new Table(new Row(900, ("MaterialResourcesID", 9)), new Row(901, ("MaterialResourcesID", 9)), new Row(910, ("MaterialResourcesID", 10)),
                new Row(999, ("MaterialResourcesID", 9)), new Row(950, ("MaterialResourcesID", 9), ("UsageType", 2))),
            // ComponentTextureFileData: 900 male, 901 female, 910 for both; 999 is not a texture of an item; 950 is
            // the glow of the male one, not its picture
            new Table(new Row(900, ("GenderIndex", 0)), new Row(901, ("GenderIndex", 1)), new Row(910, ("GenderIndex", 2)), new Row(950, ("GenderIndex", 0))));

        Assert.IsFalse(store.IsEmpty);
        Assert.AreEqual(900, store.GetTexture(50, 3, 0));
        Assert.AreEqual(901, store.GetTexture(50, 3, 1));
        Assert.AreEqual(910, store.GetTexture(50, 7, 0));
        Assert.AreEqual(910, store.GetTexture(50, 7, 1));
        Assert.AreEqual(0, store.GetTexture(50, 5, 0));
        Assert.AreEqual(0, store.GetTexture(51, 3, 0));
        Assert.IsTrue(new ItemComponentTextureStore().IsEmpty);
    }

    [Test]
    public void NpcItems_BySlot()
    {
        var store = new NpcItemDisplayStore(new Table(
            new Row(1, ("NpcModelID", 70), ("ItemSlot", NpcItemDisplayStore.Head), ("ItemDisplayInfoID", 1234)),
            new Row(2, ("NpcModelID", 70), ("ItemSlot", NpcItemDisplayStore.Cape), ("ItemDisplayInfoID", 99))));

        Assert.AreEqual(1234u, store.GetItem(70, NpcItemDisplayStore.Head));
        Assert.AreEqual(99u, store.GetItem(70, NpcItemDisplayStore.Cape));
        Assert.AreEqual(0u, store.GetItem(70, NpcItemDisplayStore.Chest));
        Assert.AreEqual(0u, store.GetItem(71, NpcItemDisplayStore.Head));
        Assert.AreEqual(0u, new NpcItemDisplayStore().GetItem(70, NpcItemDisplayStore.Head));
    }
}
