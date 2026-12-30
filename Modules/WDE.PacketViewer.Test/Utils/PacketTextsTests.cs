using NUnit.Framework;
using WDE.PacketViewer.Utils;

namespace WDE.PacketViewer.Test.Utils;

public class PacketTextsTests
{
    private const string Guid = "0x1C338000202A984000002F00007CA8A5";

    [TestCase("Moves: Full: " + Guid + " Creature\nObject Guid: Full: " + Guid + " Creature", 57, Description = "where it is told what it is")]
    [TestCase("Caster: Full: " + Guid + " Creature", 14)]
    [TestCase("Caster: Full: 0x5 Creature", null)]
    public void TheObjectIsFound(string text, int? expected) => Assert.That(PacketTexts.FindObject(text, Guid), Is.EqualTo(expected));
}
