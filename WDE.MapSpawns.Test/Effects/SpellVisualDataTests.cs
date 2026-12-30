using System.Numerics;
using WDE.MapRenderer.Managers.Effects;
using WDE.MpqReader.Structures;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
using WDE.Common.DBC;
using WDE.Common.MPQ;
using WDE.MpqReader.DBC;
using WDE.SniffRenderer.Rendering;
using WowPacketParser.Proto;

namespace WDE.MapSpawns.Test.Effects;

public class SpellVisualDataTests
{
    // a WDBC file of int/float/string columns; strings are given as-is and stored in the string block
    private static byte[] Dbc(int fields, params object[][] rows)
    {
        var strings = new MemoryStream();
        strings.WriteByte(0);
        var records = new MemoryStream();
        var writer = new BinaryWriter(records);
        foreach (var row in rows)
        {
            Assert.AreEqual(fields, row.Length);
            foreach (var value in row)
            {
                switch (value)
                {
                    case float f:
                        writer.Write(f);
                        break;
                    case string s:
                        writer.Write((int)strings.Position);
                        strings.Write(Encoding.UTF8.GetBytes(s));
                        strings.WriteByte(0);
                        break;
                    default:
                        writer.Write(Convert.ToInt32(value));
                        break;
                }
            }
        }
        var file = new MemoryStream();
        var header = new BinaryWriter(file);
        header.Write(Encoding.ASCII.GetBytes("WDBC"));
        header.Write(rows.Length);
        header.Write(fields);
        header.Write(fields * 4);
        header.Write((int)strings.Length);
        header.Write(records.ToArray());
        header.Write(strings.ToArray());
        return file.ToArray();
    }

    private static object[] Row(int fields, params (int Index, object Value)[] values)
    {
        var row = new object[fields];
        Array.Fill(row, 0);
        foreach (var (index, value) in values)
            row[index] = value;
        return row;
    }

    private static SpellVisualData Load(GameFilesVersion version)
    {
        bool cata = version == GameFilesVersion.Cataclysm_4_3_4;
        int kitFields = cata ? 39 : 38;
        int chestColumn = cata ? 5 : 4;
        int rightHandColumn = cata ? 8 : 7;
        var files = new Dictionary<string, byte[]>
        {
            ["Spell"] = Dbc(cata ? 48 : 234, Row(cata ? 48 : 234, (0, 133), (cata ? 16 : 47, 24f), (cata ? 17 : 131, 67))),
            ["SpellVisual"] = Dbc(cata ? 33 : 32, Row(cata ? 33 : 32, (0, 67), (1, 30), (2, 38), (3, 286), (4, 11), (7, 1), (8, 365), (10, 1), (16, 4), (25, 9350)),
                Row(cata ? 33 : 32, (0, 68), (10, 17), (13, 0x201), (16, 4), (26, 1f), (27, 2f), (28, 3f), (29, -3f), (30, -0.5f), (31, 4f))),
            ["SpellVisualKit"] = Dbc(kitFields,
                Row(kitFields, (0, 30), (1, -1), (2, 51), (rightHandColumn, 287)),
                // the last column: flags, 0x20 = the standing goes round for as long as an aura has the kit
                Row(kitFields, (0, 286), (1, -1), (2, 9), (chestColumn, 321), (kitFields - 1, 0x21)),
                Row(kitFields, (0, 9350), (cata ? 19 : 18, 9), (cata ? 23 : 22, 21f), (cata ? 27 : 26, 5f))),
            ["SpellVisualKitAreaModel"] = cata
                ? Dbc(7, Row(7, (0, 21), (1, "Spells\\DeathAndDecay.mdx")))
                : Dbc(3, Row(3, (0, 40), (1, "Spells\\DeathAndDecay.mdx"), (2, 21))),
            ["SpellVisualKitModelAttach"] = Dbc(cata ? 14 : 10, Row(cata ? 14 : 10, (0, 1), (1, 286), (2, 365), (3, 19), (4, 1f), (5, 2f), (6, 3f), (7, 0.5f))),
            ["SpellVisualEffectName"] = Dbc(cata ? 9 : 7,
                Row(cata ? 9 : 7, (0, 287), (1, "Fire Precast Hand"), (2, "Spells\\Fire_Precast_Hand.mdx"), (3, 1f), (4, 1f)),
                Row(cata ? 9 : 7, (0, 321), (1, "Impact"), (2, "Spells\\Fireball_Impact_Chest.mdx"), (3, 1f), (4, 2f)),
                Row(cata ? 9 : 7, (0, 365), (1, "Missile"), (2, "Spells\\Fireball_Missile_Low.mdx"), (3, 1f), (4, 1f))),
        };
        return SpellVisualData.Load(version, name => files.GetValueOrDefault(name));
    }

    [TestCase(GameFilesVersion.Wrath_3_3_5a)]
    [TestCase(GameFilesVersion.Cataclysm_4_3_4)]
    public void ReadsTheLayoutOfTheClientVersion(GameFilesVersion version)
    {
        var data = Load(version);

        Assert.IsTrue(data.TryGetSpell(133, out var visual, out var speed));
        Assert.AreEqual(24f, speed);
        Assert.AreEqual(30, visual.PrecastKit);
        Assert.AreEqual(38, visual.CastKit);
        Assert.AreEqual(286, visual.ImpactKit);
        Assert.AreEqual(11, visual.StateKit);
        Assert.AreEqual(365, visual.MissileModel);
        // numbers of the list of points: the chest and the right hand
        Assert.AreEqual(new SpellVisualPoint(34), visual.MissileTo);
        Assert.AreEqual(new SpellVisualPoint(22), visual.MissileFrom);
        // with a flag they are attachments of the model
        Assert.IsTrue(data.TryGetVisual(68, out var raw));
        Assert.AreEqual(new SpellVisualPoint(4, new Vector3(1, -2, 3)), raw.MissileFrom);
        Assert.AreEqual(new SpellVisualPoint(17, new Vector3(-3, 0.5f, 4)), raw.MissileTo);

        Assert.IsTrue(data.TryGetKit(30, out var precast));
        Assert.AreEqual(51, precast.Animation);
        Assert.AreEqual(1, precast.Effects.Length);
        Assert.AreEqual(22, precast.Effects[0].Attachment); // right hand
        Assert.AreEqual(287, precast.Effects[0].EffectName);

        // the chest column plus the extra model of SpellVisualKitModelAttach
        Assert.IsTrue(data.TryGetKit(286, out var impact));
        Assert.AreEqual(2, impact.Effects.Length);
        Assert.AreEqual(34, impact.Effects[0].Attachment);
        Assert.AreEqual(19, impact.Effects[1].Attachment);
        Assert.AreEqual(new System.Numerics.Vector3(1, 2, 3), impact.Effects[1].Offset);
        Assert.AreEqual(0.5f, impact.Effects[1].Yaw);
        Assert.IsTrue(impact.LoopsStand);
        Assert.IsFalse(precast.LoopsStand);

        Assert.IsTrue(data.TryGetEffectName(321, out var name));
        Assert.AreEqual("Spells\\Fireball_Impact_Chest.mdx", name.File.ToString());
        Assert.AreEqual(2f, name.Scale);

        Assert.IsFalse(data.TryGetSpell(1, out _, out _));
        Assert.IsFalse(data.TryGetKit(0, out _));
    }

    [TestCase(GameFilesVersion.Wrath_3_3_5a)]
    [TestCase(GameFilesVersion.Cataclysm_4_3_4)]
    public void ReadsWhatFallsOnTheAreaOfTheSpell(GameFilesVersion version)
    {
        var data = Load(version);
        Assert.IsTrue(data.TryGetSpell(133, out var visual, out _));
        Assert.IsTrue(data.TryGetKit(visual.PersistentAreaKit, out var kit));
        Assert.AreEqual(5f, kit.AreaModelRate);
        Assert.IsTrue(data.TryGetAreaModel(kit.AreaModel, out var model));
        Assert.AreEqual("Spells\\DeathAndDecay.mdx", model.File.ToString());

        Assert.IsTrue(data.TryGetKit(30, out var other));
        Assert.AreEqual(0f, other.AreaModelRate);
    }

    [Test]
    public void AreasLastFromCreateToRemove()
    {
        var builder = new SniffSpellAreaBuilder();
        var guid = Guid(1);
        builder.Create(1000, guid, 10, new System.Numerics.Vector3(1, 2, 3), 0.5f, 8);
        builder.Remove(5000, guid);
        builder.Remove(6000, guid); // out of range after destroy
        builder.Create(7000, guid, 10, default, 0, float.NaN);
        builder.Create(8000, guid, 10, default, 0, 8); // it was never seen going away

        Assert.AreEqual(3, builder.Areas.Count);
        var first = builder.Areas[0];
        Assert.AreEqual((10u, 8f, 1000L, 5000L), (first.Spell, first.Radius, first.From, first.To));
        Assert.IsFalse(first.ExistsAt(999));
        Assert.IsTrue(first.ExistsAt(1000));
        Assert.IsFalse(first.ExistsAt(5000));
        Assert.AreEqual((0f, 8000L), (builder.Areas[1].Radius, builder.Areas[1].To));
        Assert.IsTrue(builder.Areas[2].ExistsAt(long.MaxValue - 1));
    }

    [Test]
    public void FilesOfAnotherLayoutAreSkipped()
    {
        // 3.x files offered to the 4.x reader: every column count is wrong, so nothing is read
        var wrath = new Dictionary<string, byte[]>
        {
            ["Spell"] = Dbc(234, Row(234, (0, 133), (131, 67))),
            ["SpellVisual"] = Dbc(32, Row(32, (0, 67), (1, 30))),
        };
        var data = SpellVisualData.Load(GameFilesVersion.Cataclysm_4_3_4, name => wrath.GetValueOrDefault(name));
        Assert.AreEqual(0, data.SpellCount);
        Assert.AreEqual(0, data.VisualCount);
    }

    [Test]
    public void MissingBrokenAndUnsupportedDataGiveNoVisuals()
    {
        Assert.AreEqual(0, SpellVisualData.Load(GameFilesVersion.Wrath_3_3_5a, _ => null).SpellCount);
        Assert.AreEqual(0, SpellVisualData.Load(GameFilesVersion.Wrath_3_3_5a, _ => new byte[] { 1, 2, 3 }).SpellCount);
        // a header that promises more rows than the file has
        var truncated = Dbc(32, Row(32, (0, 67)));
        BitConverter.GetBytes(1000).CopyTo(truncated, 4);
        Assert.AreEqual(0, SpellVisualData.Load(GameFilesVersion.Wrath_3_3_5a, name => name == "SpellVisual" ? truncated : null).VisualCount);
        Assert.IsFalse(SpellVisualData.IsSupported(GameFilesVersion.Mop_5_4_8));
        Assert.AreEqual(0, SpellVisualData.Load(GameFilesVersion.Legion_7_3_5, _ => throw new InvalidOperationException("not read")).SpellCount);
    }

    private static UniversalGuid Guid(uint low)
    {
        var guid = new UniversalGuid { Type = UniversalHighGuid.Creature, Entry = 1 };
        guid.KindCase = UniversalGuid.KindOneofCase.Guid128;
        guid.Guid128.Low = low;
        return guid;
    }

    [Test]
    public void CastWithCastTimeGoesFromStartToGo()
    {
        var builder = new SniffSpellCastBuilder();
        var caster = Guid(1);
        var target = Guid(2);
        builder.Start(1000, caster, 133, 2500, target, null);
        var cast = builder.Go(3500, caster, 133, target, null, new[] { target });

        Assert.AreEqual(1, builder.Casts.Count);
        Assert.AreSame(cast, builder.Casts[0]);
        Assert.AreEqual(1000, cast.StartTime);
        Assert.AreEqual(3500, cast.GoTime);
        Assert.IsTrue(cast.IsCastingAt(1000));
        Assert.IsTrue(cast.IsCastingAt(3499));
        Assert.IsFalse(cast.IsCastingAt(3500));
        Assert.AreEqual(1, cast.HitTargets.Length);
    }

    [Test]
    public void InstantCastHasNoCastPhase()
    {
        var builder = new SniffSpellCastBuilder();
        var cast = builder.Go(700, Guid(1), 2645, default, null, Array.Empty<UniversalGuid>());
        Assert.AreEqual(700, cast.StartTime);
        Assert.IsTrue(cast.Went);
        Assert.IsFalse(cast.IsCastingAt(700));
    }

    [Test]
    public void FailedOrReplacedCastNeverGoes()
    {
        var builder = new SniffSpellCastBuilder();
        var caster = Guid(1);
        var failed = builder.Start(1000, caster, 133, 2500, default, null);
        builder.Fail(1800, caster, 133);
        Assert.IsFalse(failed.Went);
        Assert.IsTrue(failed.IsCastingAt(1799));
        Assert.IsFalse(failed.IsCastingAt(1800));

        // a new cast of the same unit gives up the previous one
        var first = builder.Start(5000, caster, 133, 2500, default, null);
        var second = builder.Start(5600, caster, 116, 2000, default, null);
        Assert.IsFalse(first.IsCastingAt(5600));
        Assert.IsTrue(second.IsCastingAt(5600));

        // without go or failure the cast bar ends by itself
        Assert.IsFalse(second.IsCastingAt(7600));
        Assert.AreEqual(3, builder.Casts.Count);
    }

    // a row of a Legion table
    private sealed class LegionRow : IWdcIterator
    {
        private readonly Dictionary<string, object> values = new();

        public LegionRow(int id, params (string Field, object Value)[] fields)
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

    private static SpellVisualData LoadLegion()
    {
        var tables = new Dictionary<string, LegionRow[]>
        {
            ["SpellVisualEffectName"] = [new LegionRow(10, ("ModelFileDataID", 5000), ("Scale", 2f)), new LegionRow(11, ("ModelFileDataID", 5001), ("Scale", 1f))],
            ["SpellVisualKitModelAttach"] = [new LegionRow(100, ("SpellVisualEffectNameID", 10), ("AttachmentID", 19), ("Offset", new[] { 1f, 2f, 3f }), ("Scale", 0.5f))],
            ["SpellVisualAnim"] = [new LegionRow(200, ("InitialAnimID", -1), ("LoopAnimID", 51)), new LegionRow(201, ("InitialAnimID", -1), ("LoopAnimID", -1), ("AnimKitID", 2085))],
            ["SpellVisualKitEffect"] =
            [
                new LegionRow(1, ("ParentSpellVisualKitID", 300), ("EffectType", 2), ("Effect", 100)),
                new LegionRow(2, ("ParentSpellVisualKitID", 300), ("EffectType", 6), ("Effect", 200)),
                new LegionRow(3, ("ParentSpellVisualKitID", 300), ("EffectType", 5), ("Effect", 100)), // a sound
                new LegionRow(4, ("ParentSpellVisualKitID", 301), ("EffectType", 2), ("Effect", 100)),
                new LegionRow(5, ("ParentSpellVisualKitID", 301), ("EffectType", 6), ("Effect", 201)),
                new LegionRow(6, ("ParentSpellVisualKitID", 304), ("EffectType", 13), ("Effect", 500)),
                new LegionRow(7, ("ParentSpellVisualKitID", 305), ("EffectType", 1), ("Effect", 600))
            ],
            ["SpellVisualMissile"] = [new LegionRow(1, ("SpellVisualMissileSetID", 7), ("SpellVisualEffectNameID", 11), ("Attachment", -1), ("DestinationAttachment", 34)),
                new LegionRow(2, ("SpellVisualMissileSetID", 7), ("SpellVisualEffectNameID", 12), ("Attachment", 2), ("DestinationAttachment", 34))],
            ["SpellVisual"] = [new LegionRow(400, ("SpellVisualMissileSetID", 7), ("MissileAttachment", 21), ("MissileCastOffset", new[] { 1f, 2f, 3f })), new LegionRow(401), new LegionRow(402)],
            ["SpellVisualKit"] = [new LegionRow(300, ("Flags", 0x20)), new LegionRow(301, ("Flags", 0x4))],
            ["SpellVisualEvent"] =
            [
                new LegionRow(1, ("SpellVisualID", 400), ("StartEvent", 1), ("TargetType", 1), ("SpellVisualKitID", 300)),
                new LegionRow(2, ("SpellVisualID", 400), ("StartEvent", 6), ("TargetType", 1), ("SpellVisualKitID", 302)),
                new LegionRow(3, ("SpellVisualID", 400), ("StartEvent", 6), ("TargetType", 2), ("SpellVisualKitID", 301)),
                new LegionRow(4, ("SpellVisualID", 400), ("StartEvent", 7), ("TargetType", 2), ("SpellVisualKitID", 303)),
                new LegionRow(5, ("SpellVisualID", 401), ("StartEvent", 7), ("TargetType", 2), ("SpellVisualKitID", 300)),
                new LegionRow(6, ("SpellVisualID", 401), ("StartEvent", 7), ("TargetType", 2), ("SpellVisualKitID", 304)),
                new LegionRow(7, ("SpellVisualID", 401), ("StartEvent", 7), ("TargetType", 1), ("SpellVisualKitID", 301)),
                new LegionRow(8, ("SpellVisualID", 401), ("StartEvent", 11), ("TargetType", 2), ("SpellVisualKitID", 305)),
                new LegionRow(9, ("SpellVisualID", 401), ("StartEvent", 5), ("TargetType", 3), ("SpellVisualKitID", 300)),
                new LegionRow(10, ("SpellVisualID", 401), ("StartEvent", 6), ("TargetType", 3), ("SpellVisualKitID", 301)),
                new LegionRow(11, ("SpellVisualID", 401), ("StartEvent", 8), ("TargetType", 2), ("SpellVisualKitID", 302)),
                new LegionRow(12, ("SpellVisualID", 402), ("StartEvent", 11), ("TargetType", 1), ("SpellVisualKitID", 301)),
                new LegionRow(13, ("SpellVisualID", 402), ("StartEvent", 11), ("TargetType", 2), ("SpellVisualKitID", 305))
            ],
            ["SpellChainEffects"] = [new LegionRow(700, ("TextureFileDataID", new[] { 9000, 0, 0 }), ("StartWidth", 3f), ("EndWidth", 5f), ("BlendMode", 3), ("Red", 255), ("Alpha", 255),
                    ("Flags", 0x108), ("TextureRepeatLengthU", new[] { 2f, 0f, 0f }), ("SpellChainEffectID", new[] { 701, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 })),
                new LegionRow(701, ("TextureFileDataID", new[] { 9001, 0, 0 }), ("StartWidth", 1f), ("SpellChainEffectID", new int[11]))],
            ["BeamEffect"] = [new LegionRow(500, ("BeamID", 700), ("SourceAttachID", 22), ("DestAttachID", 34))],
            ["SpellProceduralEffect"] = [new LegionRow(600, ("Type", 26), ("Value", new[] { 700f, 0f, 0f, 0f }))],
            ["SpellMisc"] = [new LegionRow(1, ("SpellID", 133), ("Speed", 45f)), new LegionRow(2, ("SpellID", 133), ("Speed", 1f), ("DifficultyID", 14))],
            ["SpellXSpellVisual"] =
            [
                new LegionRow(1, ("SpellID", 133), ("SpellVisualID", 401), ("CasterPlayerConditionID", 9)), // only for some players
                new LegionRow(2, ("SpellID", 133), ("SpellVisualID", 400)),
                new LegionRow(4, ("SpellID", 134), ("SpellVisualID", 401)),
                new LegionRow(5, ("SpellID", 135), ("SpellVisualID", 402)),
                new LegionRow(3, ("SpellID", 133), ("SpellVisualID", 401), ("DifficultyID", 14))
            ]
        };
        return SpellVisualData.LoadLegion(name => tables.GetValueOrDefault(name));
    }

    [Test]
    public void LegionSpellHasTheVisualWithoutConditions()
    {
        var data = LoadLegion();
        Assert.IsTrue(data.TryGetSpell(133, out var visual, out var speed));
        Assert.AreEqual(45f, speed);
        Assert.AreEqual(300u, visual.PrecastKit);
        Assert.AreEqual(302u, visual.CasterImpactKit);
        Assert.AreEqual(301u, visual.ImpactKit);
        Assert.AreEqual(303u, visual.StateKit);
        Assert.AreEqual(11u, visual.MissileModel);
        Assert.AreEqual(34, visual.MissileTo.Attachment);
        // the missile doesn't tell where it starts, the visual does
        Assert.AreEqual(new SpellVisualPoint(21, new Vector3(1, -2, 3)), visual.MissileFrom);
        Assert.AreEqual(1, visual.MoreMissiles.Length);
        Assert.AreEqual((12u, 2), (visual.MoreMissiles[0].MissileModel, visual.MoreMissiles[0].MissileFrom.Attachment));
    }

    [Test]
    public void LegionKitHasItsModelsAndAnimation()
    {
        var data = LoadLegion();
        Assert.IsTrue(data.TryGetKit(300, out var kit));
        Assert.IsTrue(kit.LoopsStand); // flag 0x20 of the kit
        Assert.AreEqual(51, kit.Animation);
        Assert.IsTrue(data.TryGetKit(301, out var withAnimKit));
        Assert.AreEqual(-1, withAnimKit.Animation);
        Assert.AreEqual(2085u, withAnimKit.AnimKit);
        Assert.AreEqual(1, kit.Effects.Length);
        Assert.AreEqual(19, kit.Effects[0].Attachment);
        Assert.AreEqual(0.5f, kit.Effects[0].Scale);
        Assert.AreEqual(new System.Numerics.Vector3(1, 2, 3), kit.Effects[0].Offset);
        Assert.IsTrue(data.TryGetEffectName(kit.Effects[0].EffectName, out var model));
        Assert.AreEqual(5000u, model.File.FileDataId);
        Assert.AreEqual(2f, model.Scale);
    }

    [Test]
    public void LegionKitsOfOneMomentAreOneKit()
    {
        var data = LoadLegion();
        Assert.IsTrue(data.TryGetSpell(134, out var visual, out _));
        Assert.IsTrue(data.TryGetKit(visual.StateKit, out var state));
        Assert.AreEqual(51, state.Animation);
        Assert.AreEqual(1, state.Effects.Length);
        Assert.Contains(new SpellKitChain(700, 22, 34), state.Chains);
        Assert.Contains(new SpellKitChain(701, 22, 34), state.Chains); // goes with 700
        Assert.IsTrue(data.TryGetKit(visual.ChannelKit, out var channel)); // only on the target
        Assert.AreEqual(700u, channel.Chains[0].Chain);
        Assert.AreEqual((300u, 301u, 302u), (visual.ImpactAreaKit, visual.InstantAreaKit, visual.StateDoneKit));
        // the animation of the caster, the beam from the side of the target
        Assert.IsTrue(data.TryGetSpell(135, out var both, out _));
        Assert.IsTrue(data.TryGetKit(both.ChannelKit, out var channelOfBoth));
        Assert.IsTrue(data.TryGetKit(301, out var ofCaster));
        Assert.AreNotEqual(0u, ofCaster.AnimKit);
        Assert.AreEqual((700u, ofCaster.AnimKit), (channelOfBoth.Chains[0].Chain, channelOfBoth.AnimKit));
        Assert.IsEmpty(ofCaster.Chains);
        Assert.IsTrue(data.TryGetChain(700, out var chain));
        Assert.AreEqual((3f, 5f, M2Blend.M2BlendAdd), (chain.Width, chain.EndWidth, chain.Blend));
        Assert.AreEqual((2f, true), (chain.TextureLength, chain.IsHelix));
    }

    [Test]
    public void LegionTablesCanBeMissing()
    {
        var data = SpellVisualData.LoadLegion(_ => null);
        Assert.IsFalse(data.TryGetSpell(133, out _, out _));
    }

    [Test]
    public void MissileFliesInAnArc()
    {
        var from = new Vector3(10, 0, 5);
        var to = new Vector3(40, 40, 5); // 50 yards away
        // 45 degrees: as far as it goes up at the start, a quarter of the way is the highest point
        float height = MissileFlight.ArcHeight(from, to, MathF.PI / 4);
        Assert.AreEqual(12.5f, height, 0.001f);
        Assert.AreEqual(0, MissileFlight.ArcHeight(from, to, 0));
        // thrown a bit down from a hill: it falls more and more
        Assert.AreEqual(3.75f, MissileFlight.ArcHeight(from, to with { Z = -15 }, MathF.Atan(-0.1f)), 0.001f);
        Assert.AreEqual(from, MissileFlight.Placement(from, to, 0, height, 1).Translation);
        Assert.AreEqual(to, MissileFlight.Placement(from, to, 1, height, 1).Translation);
        Assert.AreEqual(17.5f, MissileFlight.Placement(from, to, 0.5f, height, 1).Translation.Z, 0.001f);
        // the nose goes up in the angle of the start and down in the same
        var start = Vector3.TransformNormal(Vector3.UnitX, MissileFlight.Placement(from, to, 0, height, 1));
        var end = Vector3.TransformNormal(Vector3.UnitX, MissileFlight.Placement(from, to, 1, height, 1));
        Assert.AreEqual(MathF.Sin(MathF.PI / 4), start.Z, 0.001f);
        Assert.AreEqual(-MathF.Sin(MathF.PI / 4), end.Z, 0.001f);
        Assert.AreEqual(0.6f, start.X / MathF.Cos(MathF.PI / 4), 0.001f);
    }
}
