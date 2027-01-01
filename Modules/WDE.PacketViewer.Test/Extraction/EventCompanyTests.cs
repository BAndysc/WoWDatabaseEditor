using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.GameEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class EventCompanyTests
{
    private const short Midsummer = 1;
    private const uint Brazier = 181355, Pole = 181300;

    private static EventPlace Place(uint entry, float x, params short[] events) => new(true, entry, 1, new Vector3(x, 0, 0), events);

    /// <summary>A camp of the holiday at 0, and one at 1000.</summary>
    private static IEnumerable<EventPlace> Camps(int braziers, short id) =>
        Enumerable.Range(0, braziers).SelectMany(i => new[] { Place(Brazier, i, id), Place(Brazier, 1000 + i, id) });

    [TestCase(3, Midsummer, 0, true)]
    [TestCase(3, Midsummer, 4, false, Description = "it is there all year at other places")]
    [TestCase(1, Midsummer, 0, false, Description = "one alone can be there by chance")]
    [TestCase(3, (short)-Midsummer, 0, false, Description = "they are away then")]
    public void WhatStandsAmongDecorationsIsOne(int braziers, short id, int knownSpawns, bool isOne) =>
        Assert.That(new EventCompany([.. Camps(braziers, id), Place(Pole, 5), Place(Pole, 1005), Place(Pole, 500)]).Of(true, Pole, knownSpawns), Is.EqualTo(isOne ? Midsummer : (short?)null));

    [Test]
    public void WhatIsMostlyElsewhereIsNone() =>
        Assert.That(new EventCompany([.. Camps(5, Midsummer), Place(Pole, 5), Place(Pole, 500), Place(Pole, 600)]).Of(true, Pole, 0), Is.Null);
}
