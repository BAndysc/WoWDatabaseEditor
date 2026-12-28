using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;

namespace WDE.PacketViewer.Test.Extraction;

public class SeenMoneyTests
{
    private static SeenMoney Of(params uint[] coins)
    {
        var money = new SeenMoney();
        foreach (var c in coins)
            money.Add(c);
        return money;
    }

    [Test]
    public void ASingleCorpseIsTheMiddleOfTheUsualRange() => Assert.That(Of(700).Range(), Is.EqualTo((200u, 1200u)));

    [Test]
    public void TheGuessedRangeHasEverythingSeen() => Assert.That(Of(100, 1300).Range(), Is.EqualTo((100u, 1300u)));

    [Test]
    public void ManyCorpsesShowTheRange()
    {
        var money = Of(Enumerable.Range(0, 10).Select(i => 500u + (uint)i).ToArray());
        Assert.That(money.IsRangeGuessed, Is.False);
        Assert.That(money.Range(), Is.EqualTo((500u, 509u)));
    }

    [Test]
    public void ACorpseWithoutMoneyTellsNothing() => Assert.That(Of(0, 700).Range(), Is.EqualTo(Of(700).Range()));

    [Test]
    public void ACopperStaysACopper() => Assert.That(Of(1).Range(), Is.EqualTo((1u, 2u)));
}
