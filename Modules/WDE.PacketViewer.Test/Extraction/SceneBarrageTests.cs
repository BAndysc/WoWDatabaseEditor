using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneBarrageTests
{
    private const uint Beam = 72076;

    private static SceneStep Cast(int number, float place) =>
        new() { Kind = SceneStepKind.Cast, Entry = 38448, Actor = "A", Id = Beam, Time = number * 100, Packet = number, Position = [place, 0, 0] };

    [Test]
    public void ManyCastsAtChangingPlacesAreOneBarrage()
    {
        var steps = Enumerable.Range(1, 20).Select(i => Cast(i, i)).ToList();
        var barrage = SceneBarrage.Find(steps).Single();
        Assert.That(barrage.First, Is.SameAs(steps[0]));
        Assert.That(barrage.Rest, Is.EqualTo(steps[1..]));
        Assert.That(barrage.Describe(Substitute.For<IDbcSpellService>()), Does.Contain("20 times").And.Contain("every 0.1 s"));
    }

    [Test]
    public void AFewPlacesAreSteps() => Assert.That(SceneBarrage.Find([.. Enumerable.Range(1, 8).Select(i => Cast(i, i))]), Is.Empty);

    [Test]
    public void TheSamePlaceAgainAndAgainIsNoBarrage() => Assert.That(SceneBarrage.Find([.. Enumerable.Range(1, 20).Select(i => Cast(i, i % 2))]), Is.Empty);
}
