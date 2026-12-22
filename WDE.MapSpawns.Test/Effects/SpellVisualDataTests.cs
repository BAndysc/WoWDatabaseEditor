using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using NUnit.Framework;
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
            ["SpellVisual"] = Dbc(cata ? 33 : 32, Row(cata ? 33 : 32, (0, 67), (1, 30), (2, 38), (3, 286), (4, 11), (7, 1), (8, 365), (10, 1), (16, 22), (25, 9350))),
            ["SpellVisualKit"] = Dbc(kitFields,
                Row(kitFields, (0, 30), (1, -1), (2, 51), (rightHandColumn, 287)),
                Row(kitFields, (0, 286), (1, -1), (2, 9), (chestColumn, 321)),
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
        Assert.AreEqual(1, visual.MissileDestinationAttachment);
        Assert.AreEqual(22, visual.MissileAttachment);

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

        Assert.IsTrue(data.TryGetEffectName(321, out var name));
        Assert.AreEqual("Spells\\Fireball_Impact_Chest.mdx", name.FileName);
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
        Assert.AreEqual("Spells\\DeathAndDecay.mdx", model.FileName);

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
        Assert.IsFalse(SpellVisualData.IsSupported(GameFilesVersion.Legion_7_3_5));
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
}
