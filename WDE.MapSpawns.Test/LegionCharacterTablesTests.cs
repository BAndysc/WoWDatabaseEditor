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
    internal sealed class Row : IWdcIterator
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

    internal sealed class Table : IWDC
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

    // the look of an orc: hair of a style and a color, a face which goes with a color of the skin
    private static CharacterLookStore Looks()
    {
        const int layout = 105, orc = 2, male = 0;
        return new CharacterLookStore(
            options: new Table(
                new Row(1, ("CreatureDisplayInfoExtraID", 71), ("ChrCustomizationChoiceID", 359)),  // skin
                new Row(2, ("CreatureDisplayInfoExtraID", 71), ("ChrCustomizationChoiceID", 388)),  // face
                new Row(3, ("CreatureDisplayInfoExtraID", 71), ("ChrCustomizationChoiceID", 407)),  // hair style
                new Row(4, ("CreatureDisplayInfoExtraID", 71), ("ChrCustomizationChoiceID", 420)),  // hair color
                new Row(5, ("CreatureDisplayInfoExtraID", 72), ("ChrCustomizationChoiceID", 421))),
            elementRows: new Table(
                new Row(10, ("ChrCustomizationChoiceID", 407), ("ChrCustomizationGeosetID", 500)),
                new Row(11, ("ChrCustomizationChoiceID", 420), ("ChrCustomizationMaterialID", 600)),
                new Row(12, ("ChrCustomizationChoiceID", 421), ("ChrCustomizationMaterialID", 601)),
                // the eyes of the face: these with the chosen skin, those with another one
                new Row(13, ("ChrCustomizationChoiceID", 388), ("RelatedChrCustomizationChoiceID", 359), ("ChrCustomizationMaterialID", 602)),
                new Row(14, ("ChrCustomizationChoiceID", 388), ("RelatedChrCustomizationChoiceID", 360), ("ChrCustomizationMaterialID", 603)),
                new Row(15, ("ChrCustomizationChoiceID", 388), ("RelatedChrCustomizationChoiceID", 360), ("ChrCustomizationGeosetID", 501))),
            geosets: new Table(
                new Row(500, ("GeosetType", 0), ("GeosetID", 6)),
                new Row(501, ("GeosetType", 32), ("GeosetID", 2))),
            materials: new Table(
                new Row(600, ("ChrModelTextureTargetID", 10), ("MaterialResourcesID", 9000)),
                new Row(601, ("ChrModelTextureTargetID", 10), ("MaterialResourcesID", 9001)),
                new Row(602, ("ChrModelTextureTargetID", 25), ("MaterialResourcesID", 9002)),
                new Row(603, ("ChrModelTextureTargetID", 25), ("MaterialResourcesID", 9003))),
            layers: new Table(
                new Row(1, ("CharComponentTextureLayoutsID", layout), ("TextureType", 6), ("ChrModelTextureTargetID", new[] { 10, 0 })),
                new Row(2, ("CharComponentTextureLayoutsID", layout), ("TextureType", 19), ("ChrModelTextureTargetID", new[] { 25, 0 })),
                // the same place of a texture is another kind of texture in another model
                new Row(3, ("CharComponentTextureLayoutsID", 7), ("TextureType", 8), ("ChrModelTextureTargetID", new[] { 10, 0 }))),
            raceModels: new Table(
                new Row(20, ("ChrRacesID", orc), ("Sex", male), ("ChrModelID", 4)),
                new Row(5, ("ChrRacesID", orc), ("Sex", male), ("ChrModelID", 3))),
            models: new Table(
                new Row(3, ("CharComponentTextureLayoutID", layout)),
                new Row(4, ("CharComponentTextureLayoutID", 7))),
            textureFiles: new TextureFileDataStore(new Table(
                new Row(918874, ("MaterialResourcesID", 9000)),
                new Row(918875, ("MaterialResourcesID", 9001)),
                new Row(3492833, ("MaterialResourcesID", 9002)),
                new Row(3492834, ("MaterialResourcesID", 9003)))));
    }

    [Test]
    public void Look_ThePartsAndTheTexturesOfItsChoices()
    {
        var geosets = new int[64];
        var textures = new uint[32];
        geosets[32] = 3201;

        Assert.IsTrue(Looks().Apply(71, 2, 0, geosets, textures));

        Assert.AreEqual(6, geosets[0], "the hair of the style");
        Assert.AreEqual(918874u, textures[6], "the hair of the color, as the first model of the race names its textures");
        Assert.AreEqual(3492833u, textures[19], "what goes with the chosen skin");
        Assert.AreEqual(3201, geosets[32], "what goes with another skin is left out");
    }

    [Test]
    public void Look_WhichNobodyKnows()
    {
        var geosets = new int[64];
        var textures = new uint[32];

        Assert.IsFalse(Looks().Apply(5, 2, 0, geosets, textures));
        Assert.IsTrue(new CharacterLookStore().IsEmpty);
        Assert.IsFalse(Looks().IsEmpty);
    }

    [Test]
    public void Player_TheOldNumbersAreChoicesOfTheirKind()
    {
        var empty = new Table();
        var store = new CharacterLookStore(empty,
            new Table(
                new Row(1, ("ChrCustomizationChoiceID", 11), ("ChrCustomizationMaterialID", 1)),
                new Row(2, ("ChrCustomizationChoiceID", 21), ("RelatedChrCustomizationChoiceID", 11), ("ChrCustomizationMaterialID", 2)),
                new Row(3, ("ChrCustomizationChoiceID", 21), ("RelatedChrCustomizationChoiceID", 10), ("ChrCustomizationMaterialID", 3))),
            empty,
            new Table(
                new Row(1, ("ChrModelTextureTargetID", 1), ("MaterialResourcesID", 100)),
                new Row(2, ("ChrModelTextureTargetID", 5), ("MaterialResourcesID", 101)),
                new Row(3, ("ChrModelTextureTargetID", 5), ("MaterialResourcesID", 102))),
            new Table(
                new Row(1, ("CharComponentTextureLayoutsID", 7), ("TextureType", 1), ("Layer", 3), ("BlendMode", 15), ("TextureSectionTypeBitMask", 0x400), ("ChrModelTextureTargetID", new[] { 5, 0 })),
                new Row(2, ("CharComponentTextureLayoutsID", 7), ("TextureType", 1), ("Layer", 0), ("BlendMode", 1), ("TextureSectionTypeBitMask", -1), ("ChrModelTextureTargetID", new[] { 1, 0 }))),
            new Table(new Row(1, ("ChrRacesID", 1), ("Sex", 0), ("ChrModelID", 4))),
            new Table(new Row(4, ("CharComponentTextureLayoutID", 7), ("DisplayID", 57899))),
            new TextureFileDataStore(new Table(
                new Row(1000, ("MaterialResourcesID", 100)), new Row(1001, ("MaterialResourcesID", 101)), new Row(1002, ("MaterialResourcesID", 102)))),
            new Table(
                new Row(1, ("ChrModelID", 4), ("ChrCustomizationID", 1)),
                new Row(2, ("ChrModelID", 4), ("ChrCustomizationID", 2)),
                // the color of the eyes is also of the kind of the face, but the number is that of the face
                new Row(3, ("ChrModelID", 4), ("ChrCustomizationID", 2)),
                new Row(4, ("ChrModelID", 4), ("ChrCustomizationID", 13)),
                new Row(5, ("ChrModelID", 4), ("Requirement", 12))),
            new Table(
                new Row(10, ("ChrCustomizationOptionID", 1), ("OrderIndex", 0)), new Row(11, ("ChrCustomizationOptionID", 1), ("OrderIndex", 1)),
                new Row(20, ("ChrCustomizationOptionID", 2), ("OrderIndex", 0)), new Row(21, ("ChrCustomizationOptionID", 2), ("OrderIndex", 1)),
                new Row(30, ("ChrCustomizationOptionID", 3), ("OrderIndex", 0)), new Row(31, ("ChrCustomizationOptionID", 3), ("OrderIndex", 1)),
                new Row(40, ("ChrCustomizationOptionID", 4), ("OrderIndex", 1)),
                new Row(50, ("ChrCustomizationOptionID", 5), ("OrderIndex", 0))),
            new Table(new Row(7, ("Width", 2048), ("Height", 1024))),
            new Table(new Row(1, ("CharComponentTextureLayoutID", 7), ("SectionType", 10), ("X", 1024), ("Y", 0), ("Width", 1024), ("Height", 1024))));

        Assert.AreEqual(57899u, store.GetDisplay(1, 0));
        var choices = store.GetChoices(1, 0, new byte[] { 1, 1 });
        CollectionAssert.AreEqual(new[] { 11, 21, 30 }, choices);
        CollectionAssert.AreEqual(new[] { 10, 20, 30 }, store.GetChoices(1, 0, new byte[] { 99, 99 }), "a number nobody has is the first one");

        var skin = new List<CharacterSkinLayer>();
        store.Apply(choices, 1, 0, new int[64], new uint[32], skin);
        CollectionAssert.AreEqual(new[]
        {
            new CharacterSkinLayer(1000, 0, 1, default),
            new CharacterSkinLayer(1001, 3, 15, new CharacterSkinPlace(256, 0, 256, 256))
        }, skin, "the skin first, then the face of this skin");
    }

    [Test]
    public void Helmet_HidesTheHairOfTheRaceItSays()
    {
        var store = new HelmetHidesStore(new Table(
            new Row(1, ("HelmetGeosetVisDataID", 246), ("RaceID", 1), ("HideGeosetGroup", 0)),
            new Row(2, ("HelmetGeosetVisDataID", 246), ("RaceID", 1), ("HideGeosetGroup", 35))));

        Assert.AreEqual(1UL | 1UL << 35, store.Get(246, 1));
        Assert.AreEqual(0UL, store.Get(246, 2));

        var groups = new int[64];
        groups[0] = 6; groups[1] = 104; groups[35] = 3502;
        WDE.MapRenderer.Managers.CharacterGeosets.Hide(groups, store.Get(246, 1));
        Assert.AreEqual(1, groups[0], "a bare head");
        Assert.AreEqual(104, groups[1], "the beard stays");
        Assert.AreEqual(3500, groups[35]);
    }
}
