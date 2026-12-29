using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;

namespace WDE.PacketViewer.Test.Extraction;

public class LinkedTrapsTests
{
    private const uint Egg = 190660, Nest = 190661;

    private static IGameObjectTemplate Template(uint entry, GameobjectType type, int index = 0, uint value = 0)
    {
        var template = Substitute.For<IGameObjectTemplate>();
        template.Entry.Returns(entry);
        template.Type.Returns(type);
        template.DataCount.Returns(24u);
        template[index].Returns(value);
        return template;
    }

    [TestCase(GameobjectType.Chest, 7, true)]
    [TestCase(GameobjectType.Goober, 12, true)]
    [TestCase(GameobjectType.Chest, 6, false, Description = "another column")]
    public void TheObjectBringsItsTrap(GameobjectType type, int index, bool isLinked)
    {
        var traps = new LinkedTraps([Template(Egg, type, index, Nest)]);
        Assert.That(traps.Contains(Template(Nest, GameobjectType.Trap)), Is.EqualTo(isLinked));
        Assert.That(traps.Contains(Template(Nest, GameobjectType.Generic)), Is.False);
    }
}
