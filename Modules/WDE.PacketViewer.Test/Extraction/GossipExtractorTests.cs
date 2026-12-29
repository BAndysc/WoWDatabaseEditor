using System.Linq;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Test.Extraction;

public class GossipExtractorTests
{
    private static GossipWindowOption Option(uint index, string text) => new(index, 0, text);

    [TestCase(GameDefines.NpcFlags.Gossip, true)]
    [TestCase(GameDefines.NpcFlags.Gossip | GameDefines.NpcFlags.Vendor, false)]
    public void WhoIsNoVendorHasNoOptionForIt(GameDefines.NpcFlags flags, bool isLeftOut)
    {
        var pets = new GossipWindowOption(2, (int)GossipOptionIcon.Vendor, "I'm looking for a lost companion.");
        Assert.That(GossipExtractor.WithoutService([Option(0, "Who are you?"), pets], flags), isLeftOut ? Is.EqualTo(new[] { pets }) : Is.Empty);
    }

    [Test]
    public void WindowsOfAMenuAreJoinedAndOptionsLinked()
    {
        var menus = GossipExtractor.Find(new[]
        {
            new[]
            {
                new GossipWindow(1, 100, true, 10, 1000, new[] { Option(0, "Who are you?") }) { IsFirst = true },
                new GossipWindow(2, 100, true, 11, 1001, new[] { Option(0, "Go on.") }) { OpenedBy = new GossipChoice(10, 0) },
                // made by a script
                new GossipWindow(3, 100, true, 0, 1002, new[] { Option(0, "?") }) { OpenedBy = new GossipChoice(11, 0) },
            },
            new[] { new GossipWindow(5, 101, true, 10, 1005, new[] { Option(0, "Who is it?"), Option(3, "Bye.") }) }
        });
        Assert.That(menus.Keys, Is.EquivalentTo(new[] { 10u, 11u }));
        Assert.That(menus[10].Texts, Is.EqualTo(new[] { 1000u, 1005u }));
        Assert.That(menus[10].Entries, Is.EqualTo(new[] { 100u, 101u }));
        Assert.That(menus[10].Options.Keys, Is.EqualTo(new[] { 0u, 3u }));
        Assert.That(menus[10].Changing, Is.EqualTo(new[] { 0u }));
        Assert.That(menus[10].Links[0], Is.EqualTo(11));
        Assert.That(menus[11].Links, Is.Empty);
    }

    [Test]
    public void OptionsAreComparedByTextThenByNumber()
    {
        var known = new IGossipMenuOption[]
        {
            new AbstractGossipMenuOption { OptionIndex = 0, Text = "I am $n." },
            new AbstractGossipMenuOption { OptionIndex = 1, Text = "Another." },
        };
        var (missing, conflicts) = GossipExtractor.Compare(new[] { Option(2, "I am Someone."), Option(1, "Something else."), Option(3, "New.") }, known);
        Assert.That(missing.Select(m => m.Index), Is.EqualTo(new[] { 3u }));
        Assert.That(conflicts.Select(c => (c.Sniff.Index, c.Database.OptionIndex)), Is.EqualTo(new[] { (1u, 1u) }));
    }
}
