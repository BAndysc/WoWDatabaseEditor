using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;

namespace WDE.PacketViewer.Test.Extraction;

public class SpellNamesakesTests
{
    private const uint Drain = 79616, OtherDrain = 79619, Bolt = 9;

    [TestCase(false, 1)]
    [TestCase(true, 0, Description = "one creature cast both")]
    public void SpellsOfOneNameInDifferentFights(bool alsoTogether, int found)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.SpellCount.Returns(3);
        spells.GetName(Drain).Returns("Drain Life");
        spells.GetName(OtherDrain).Returns("Drain Life");
        spells.GetName(Bolt).Returns("Bolt");
        List<uint[]> casts = [[Drain, Bolt], [Drain], [OtherDrain], [OtherDrain, Bolt]];
        if (alsoTogether)
            casts.Add([Drain, OtherDrain]);
        var fights = casts.ConvertAll(ofFight =>
        {
            var fight = new Fight { Guid = "c", FirstPacket = 1, StartMs = 0, SeenFromMs = 0, EndMs = 30000 };
            fight.Casts.AddRange(ofFight.Select((spell, i) => new FightCast(spell, i * 5000, i, null, false)));
            return fight;
        });
        Assert.That(SpellNamesakes.Find(fights, [Drain, OtherDrain, Bolt], spells).ToList(), Has.Count.EqualTo(found));
    }
}
