using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class EmoteSharesTests
{
    private static List<uint> Spread(int slots, params (uint Emote, int Times)[] seen) =>
        EmoteShares.Spread([.. seen.Select(s => s.Emote)], seen.ToDictionary(s => s.Emote, s => s.Times), slots);

    [Test]
    public void AFrequentEmoteIsThereSeveralTimes()
    {
        Assert.That(Spread(6, (92, 53), (6, 12), (273, 10), (274, 9), (1, 8), (5, 8)), Is.EqualTo(new uint[] { 92, 6, 273, 274, 1, 5 }));
        Assert.That(Spread(6, (92, 53), (6, 12), (273, 10), (274, 9)), Is.EqualTo(new uint[] { 92, 92, 92, 6, 273, 274 }), "there are places left");
        Assert.That(Spread(3, (1, 80), (2, 20)), Is.EqualTo(new uint[] { 1, 1, 2 }));
    }

    [Test]
    public void SmallDifferencesAreChance()
    {
        Assert.That(Spread(6, (1, 3), (2, 2), (3, 2)), Is.EqualTo(new uint[] { 1, 2, 3 }));
        Assert.That(Spread(2, (1, 5), (2, 5), (3, 4)), Is.EqualTo(new uint[] { 1, 2 }));
        Assert.That(Spread(6, (1, 5)), Is.EqualTo(new uint[] { 1 }));
    }
}
