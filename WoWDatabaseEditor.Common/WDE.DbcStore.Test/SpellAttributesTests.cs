using System;
using System.IO;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.DbcStore.FastReader;
using WDE.DbcStore.Spells;
using WDE.DbcStore.Spells.Tbc;
using WDE.DbcStore.Spells.Wrath;

namespace WDE.DbcStore.Test;

public class SpellAttributesTests
{
    private const uint Spell = 7;
    /// <summary>More than each version has.</summary>
    private const int SpellFields = 240, CastTimeFields = 4, SkillFields = 14;

    private string folder = null!;

    [SetUp]
    public void MakeFolder() => folder = Directory.CreateTempSubdirectory("dbc").FullName;

    [TearDown]
    public void DeleteFolder() => Directory.Delete(folder, true);

    [Test]
    public void SpellsHaveTheirAttributes([Values] bool isWrath)
    {
        var opener = new DatabaseClientFileOpener(null!, null!);
        IDbcSpellService service;
        IDbcSpellLoader loader;
        if (isWrath)
        {
            var wrath = new WrathSpellService(opener);
            (service, loader) = (wrath, wrath);
        }
        else
        {
            var tbc = new TbcSpellService(opener);
            (service, loader) = (tbc, tbc);
        }
        var row = new uint[SpellFields];
        row[0] = Spell;
        row[isWrath ? 5 : 6] = (uint)SpellAttr1.IsChannelled;
        Write("SpellCastTimes.dbc", new uint[CastTimeFields]);
        Write("Spell.dbc", row);
        Write("SkillLineAbility.dbc", new uint[SkillFields]);

        loader.Load(folder, default);

        Assert.That(service.GetAttributes<SpellAttr1>(Spell), Is.EqualTo(SpellAttr1.IsChannelled));
        Assert.That(service.GetAttributes<SpellAttr0>(Spell), Is.EqualTo(default(SpellAttr0)));
        Assert.That(service.GetAttributes<SpellAttr1>(Spell + 1), Is.EqualTo(default(SpellAttr1)), "there is no such spell");
    }

    [Test]
    public void NegativeDurationsNeverEnd()
    {
        Assert.That(SpellDurations.FromMilliseconds(-1), Is.EqualTo(TimeSpan.MaxValue));
        Assert.That(SpellDurations.FromMilliseconds(0), Is.Null);
        Assert.That(SpellDurations.FromMilliseconds(1500), Is.EqualTo(TimeSpan.FromSeconds(1.5)));
    }

    /// <summary>A table with one row.</summary>
    private void Write(string file, uint[] row)
    {
        using var writer = new BinaryWriter(File.Create(Path.Join(folder, file)));
        writer.Write(FastDbcReader.WDBC);
        writer.Write(1);
        writer.Write(row.Length);
        writer.Write(row.Length * sizeof(uint));
        writer.Write(1);
        foreach (var value in row)
            writer.Write(value);
        writer.Write((byte)0);
    }
}
