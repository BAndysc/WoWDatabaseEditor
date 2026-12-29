using System.Collections.Generic;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Mcp;

public class SpellsOfDifficultiesTests
{
    [Test]
    public void EachDifficultyStandsForTheNormalSpell() => Assert.That(SpellsOfDifficulties.NormalOf([new SpellDifficulty(10, 11, 12, 0), new SpellDifficulty(20, 0, 21, 0), new SpellDifficulty(30, 30, 0, 0)]),
        Is.EquivalentTo(new Dictionary<uint, uint> { [11] = 10, [12] = 10 }));
}
