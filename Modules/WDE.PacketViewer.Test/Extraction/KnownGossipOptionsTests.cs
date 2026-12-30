using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Test.Extraction;

public class KnownGossipOptionsTests
{
    private const uint Jailor = 39062, InSniff = 10972, InDatabase = 10974;
    private const string Ready = "I'm ready to face my challenge.";

    private static IGossipMenuOption Option(uint menu, uint index) => new AbstractGossipMenuOption { MenuId = menu, OptionIndex = index, Text = Ready };

    /// <param name="ownIndex">of the option in the menu with the number of the sniff, null = that menu has none</param>
    /// <param name="hasOther">the creature has the option in another menu</param>
    /// <param name="expected">in the note, null = there is none</param>
    [TestCase(1u, true, null)]
    [TestCase(0u, true, "option 1 of the menu 10974")]
    [TestCase(0u, false, "option 0 of the menu 10972")]
    [TestCase(null, false, "gossip:menu:10972")]
    public async Task AnOptionWithOtherNumbersIsNamed(uint? ownIndex, bool hasOther, string? expected)
    {
        var database = Substitute.For<ICachedDatabaseProvider>();
        IGossipMenuOption[] own = ownIndex is { } index ? [Option(InSniff, index)] : [], others = hasOther ? [Option(InDatabase, 1)] : [];
        database.GetGossipMenuOptionsAsync(InSniff).Returns(own);
        database.GetGossipMenuOptionsAsync(InDatabase).Returns(others);
        var menus = Substitute.For<ICreatureGossipMenusProvider>();
        menus.GetMenus(Jailor).Returns([InDatabase]);
        var selected = new SceneTrigger { Kind = SceneTriggerKind.GossipSelect, Id = InSniff, Option = 1, Entry = Jailor, OptionText = Ready, TimeMs = 0, Description = "" };

        var note = await new KnownGossipOptions(database, menus).NoteOf(selected);
        Assert.That(note, expected == null ? Is.Null : Does.Contain(expected));
    }
}
