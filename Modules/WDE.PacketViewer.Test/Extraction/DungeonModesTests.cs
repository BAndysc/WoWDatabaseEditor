using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;

namespace WDE.PacketViewer.Test.Extraction;

public class DungeonModesTests
{
    [TestCase(DungeonModes.Normal, 0x2)]
    [TestCase(DungeonModes.Heroic, 0x4)]
    [TestCase(DungeonModes.HeroicOf10 | DungeonModes.HeroicOf25, 0x18)]
    public void TheFlagsOfEventsAreReadBack(DungeonModes modes, int flags)
    {
        Assert.That(modes.ToEventFlags(), Is.EqualTo(flags));
        Assert.That(DungeonModesExtensions.FromEventFlags(flags | 0x1 | 0x400), Is.EqualTo(modes));
    }

    [Test]
    public void TheDifficultiesAreReadBack([Values(DungeonModes.Normal, DungeonModes.Heroic, DungeonModes.HeroicOf10, DungeonModes.HeroicOf25)] DungeonModes mode) =>
        Assert.That(DungeonModesExtensions.FromDifficulties(mode.ToDifficulties()), Is.EqualTo(mode));

    [Test]
    public void EachCoreHasItsOwnWayToLimitAnEvent()
    {
        var e = new SmartEvent { Id = SmartEventType.Aggro, Flags = SmartEventFlags.NotRepeatable };
        Assert.That(new AzerothSmartScriptDialect().Only(e, DungeonModes.Heroic).Flags, Is.EqualTo((SmartEventFlags)0x5));
        var ofMaster = new MasterSmartScriptDialect().Only(e, DungeonModes.Heroic);
        Assert.That(ofMaster.Flags, Is.EqualTo(SmartEventFlags.NotRepeatable));
        Assert.That(ofMaster.Difficulties, Is.EqualTo(new long[] { 2, 4 }));
        Assert.That(new MasterSmartScriptDialect().Only(e, DungeonModes.None), Is.SameAs(e));
    }
}
