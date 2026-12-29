using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.QueryGenerators.Base;
using WDE.QueryGenerators.Models;

namespace WDE.PacketViewer.Test.Extraction;

public class CreatureTemplateExtractorTests
{
    private static readonly AbstractCreatureTemplate Template = new()
    {
        Entry = 5, Name = "Guard", FactionTemplate = 35, SpeedWalk = 1, SpeedRun = 1.14286f, NpcFlags = GameDefines.NpcFlags.Gossip | GameDefines.NpcFlags.Trainer
    };

    private static SniffCreatureLook Look(uint faction = 35, GameDefines.NpcFlags flags = 0, float walk = 1, float run = 1.142857f) =>
        new(faction, (uint)flags, default, walk, run);

    [Test]
    public void SameIsNoChange()
    {
        // (the trainer flag isn't shown to every player, a rounded speed is the same)
        Assert.That(CreatureTemplateExtractor.Compare(Template, new[] { Look(flags: GameDefines.NpcFlags.Gossip) }, true), Is.Null);
        // the sniff does not tell
        Assert.That(CreatureTemplateExtractor.Compare(Template, new[] { Look(0, 0, 0, 0) }, true), Is.Null);
    }

    [Test]
    public void OnlyWhatDiffersIsChanged()
    {
        var update = CreatureTemplateExtractor.Compare(Template, new[] { Look(14, GameDefines.NpcFlags.Vendor, 1.6f), Look(14, GameDefines.NpcFlags.Gossip | GameDefines.NpcFlags.SpellClick, 1.6f) }, true)!.Value;
        Assert.That(update.Faction, Is.EqualTo(14));
        Assert.That(update.AddNpcFlags, Is.EqualTo((uint)GameDefines.NpcFlags.Vendor));
        Assert.That(update.SpeedWalk, Is.EqualTo(1.6f));
        Assert.That(update.SpeedRun, Is.Null);
    }

    [Test]
    public void WhatDiffersBetweenThemIsNotOfTheTemplate()
    {
        Assert.That(CreatureTemplateExtractor.Compare(Template, new[] { Look(14), Look(), Look(14, run: 0.5f), Look(run: 3) }, true), Is.Null);
        // one of many with a spell on it
        Assert.That(CreatureTemplateExtractor.Compare(Template, new[] { Look(), Look(), Look(), Look(run: 3) }, true), Is.Null);
    }

    [Test]
    public void NpcFlagsOfTheFirstClientAreNotCompared()
    {
        Assert.That(CreatureTemplateExtractor.Compare(Template, new[] { Look(flags: GameDefines.NpcFlags.Vendor) }, false), Is.Null);
    }

    [Test]
    public void UsualSpeedsOfANewerClientAreLeftOut()
    {
        var update = CreatureTemplateExtractor.WithoutUsualSpeeds(new CreatureTemplateUpdate { Faction = 14, SpeedWalk = 1, SpeedRun = 1.14286f });
        Assert.That((update.Faction, update.SpeedWalk, update.SpeedRun), Is.EqualTo(((uint?)14, (float?)null, (float?)null)));
        Assert.That(CreatureTemplateExtractor.WithoutUsualSpeeds(new CreatureTemplateUpdate { SpeedRun = 1.42857f }).SpeedRun, Is.EqualTo(1.42857f));
    }

    [Test]
    public void MissingEquipment()
    {
        var sword = new EquipmentItems(1, 0, 0);
        var bow = new EquipmentItems(0, 0, 2);
        var missing = EquipmentPlan.FindMissing(new[] { bow, sword, default, sword, new EquipmentItems(3, 0, 0) }, new[] { new EquipmentItems(3, 0, 0) });
        Assert.That(missing, Is.EqualTo(new HeldItems[] { new(sword, 2), new(bow, 1) }));
    }
}
