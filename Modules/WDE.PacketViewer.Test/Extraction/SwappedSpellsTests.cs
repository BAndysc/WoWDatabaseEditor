using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class SwappedSpellsTests
{
    private const uint Frostbolt = 15530, OtherFrostbolt = 9672, Cleave = 5;

    [TestCase("Ravenous Claw", "Claw", true)]
    [TestCase("Claw", "Claw", true)]
    [TestCase("Bearclaw", "claw", false)]
    [TestCase("Claw", "", false)]
    [TestCase("Shadow Bolt", "Shadow Bolt Volley", false)]
    public void NamesOfOneKind(string a, string b, bool areAlike)
    {
        Assert.That(SpellNames.AreAlike(a, b), Is.EqualTo(areAlike));
        Assert.That(SpellNames.AreAlike(b, a), Is.EqualTo(areAlike));
    }

    [TestCase(7u, OtherFrostbolt, true)]
    [TestCase(3u, OtherFrostbolt, false, Description = "a client of that time")]
    [TestCase(7u, Cleave, false, Description = "another spell is no replacement")]
    public void ANamesakeOfANewerClientIsAQuestion(uint client, uint newSpell, bool isAsked)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.GetName(Arg.Any<uint>()).Returns("Frostbolt");
        spells.GetName(Cleave).Returns("Cleave");
        var note = SwappedSpells.NoteOf([Frostbolt], [newSpell], spells, [new SniffAge(client, 3)]);
        Assert.That(note != null && DraftQuestion.Is(note), Is.EqualTo(isAsked));
    }
}
