using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellNamesakeTests
{
    [Test]
    public void OnlyASpellWithItsOwnNameHasNoVariant()
    {
        const uint bolt = 1, heroicBolt = 2, ritual = 3;
        var spells = Substitute.For<IDbcSpellService>();
        spells.SpellCount.Returns(3);
        spells.Exists(Arg.Any<uint>()).Returns(true);
        spells.GetSpellId(Arg.Any<int>()).Returns(call => (uint)call.Arg<int>() + 1);
        spells.GetName(Arg.Any<uint>()).Returns(call => call.Arg<uint>() == ritual ? "Ritual" : "Bolt");
        Assert.That(spells.WithoutNamesake([heroicBolt, ritual]), Is.EquivalentTo(new[] { ritual }));
        Assert.That(spells.WithoutNamesake([bolt]), Is.Empty);
    }
}
