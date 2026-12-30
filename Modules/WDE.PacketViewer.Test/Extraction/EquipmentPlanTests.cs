using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Test.Extraction;

public class EquipmentPlanTests
{
    private static readonly EquipmentItems Nothing = default, Axe = new(1, 0, 0), Sword = new(2, 3, 0), Bow = new(0, 0, 4);
    private static readonly EquipmentRules Trinity = new(true, true), Cata = new(true, false), Mangos = new(false, false);

    private static SpawnEquipment Spawn(uint guid, EquipmentItems items) => new(guid, new HeldSet(items));

    [Test]
    public void TheFirstSetGoesToAllSpawnsWhichWouldHoldNothing()
    {
        SeenHands[] seen = [new(1, Axe), new(2, Axe)];
        SpawnEquipment[] spawns = [Spawn(1, Nothing), Spawn(2, Nothing), Spawn(3, Nothing)];
        var plan = EquipmentPlan.Find(seen, [], spawns, Trinity);
        Assert.That(plan.ForEntry, Is.EqualTo(new HeldSet(Axe)));
        Assert.That(plan.Spawns, Is.Empty);

        plan = EquipmentPlan.Find([.. seen, new SeenHands(3, Nothing)], [], spawns, Trinity);
        Assert.That(plan.ForEntry, Is.Null, "one held nothing");
        Assert.That(plan.Spawns, Is.EqualTo(new[] { Spawn(1, Axe), Spawn(2, Axe) }));
    }

    [Test]
    public void SeveralSetsAreRandom()
    {
        var plan = EquipmentPlan.Find([new(1, Axe), new(2, Sword)], [], [Spawn(1, Nothing), Spawn(2, Nothing)], Trinity);
        Assert.That(plan.ForEntry, Is.EqualTo(HeldSet.Random));
        Assert.That(plan.Spawns, Is.Empty);
        Assert.That(plan.Missing, Has.Count.EqualTo(2));
    }

    [Test]
    public void ASpawnWithTheWrongOneOfItsSetsGetsTheOneItHeld()
    {
        EquipmentSet[] known = [new(1, Axe), new(2, Sword)];
        SpawnEquipment[] spawns = [Spawn(1, Axe), Spawn(2, Axe), new(3, HeldSet.Random)];
        var plan = EquipmentPlan.Find([new(1, Axe), new(2, Sword), new(3, Sword)], known, spawns, Cata);
        Assert.That(plan.ForEntry, Is.Null);
        Assert.That(plan.Spawns, Is.EqualTo(new[] { Spawn(2, Sword) }));
    }

    [Test]
    public void AllSpawnsWithTheSameChangeAreOneOfTheEntry()
    {
        var plan = EquipmentPlan.Find([new(1, Axe), new(2, Axe)], [new(1, Axe)], [Spawn(1, Nothing), Spawn(2, Nothing)], Trinity);
        Assert.That(plan.ForEntry, Is.EqualTo(new HeldSet(Axe)));
        Assert.That(plan.Spawns, Is.Empty);
        Assert.That(plan.Replaces, Is.False);
    }

    [TestCase(true, "hold nothing")]
    [TestCase(false, "another set")]
    public void ItTellsWhetherTheSpawnsHaveNoSet(bool isWithout, string expected)
    {
        SpawnEquipment[] spawns = [Spawn(1, isWithout ? Nothing : Sword), Spawn(2, Axe)];
        var plan = EquipmentPlan.Find([new(1, Axe), new(2, Axe)], [new(1, Axe), new(2, Sword)], spawns, Trinity);
        Assert.That(plan.DifferenceTo(spawns), Does.Contain(expected));
    }

    [Test]
    public void WithOneSetPerEntryTheOthersAreOfSingleSpawns()
    {
        SeenHands[] seen = [new(1, Axe), new(2, Sword), new(3, Bow), new(3, Axe), new(null, Bow)];
        SpawnEquipment[] spawns = [Spawn(1, Axe), Spawn(2, Axe), Spawn(3, Axe), Spawn(4, Axe)];
        var plan = EquipmentPlan.Find(seen, [new(7, Axe)], spawns, Mangos);
        Assert.That(plan.ForEntry, Is.Null);
        Assert.That(plan.Spawns, Is.EqualTo(new[] { Spawn(2, Sword) }), "3 held different ones, nobody can say which");
    }

    [Test]
    public void ASetNobodyHeldIsReplacedByTheUsualOne()
    {
        SeenHands[] seen = [new(1, Sword), new(2, Sword), new(3, Bow)];
        SpawnEquipment[] spawns = [Spawn(1, Axe), Spawn(2, Axe), Spawn(3, Axe)];
        var plan = EquipmentPlan.Find(seen, [new(7, Axe)], spawns, Mangos);
        Assert.That(plan.Replaces);
        Assert.That(plan.ForEntry, Is.EqualTo(new HeldSet(Sword)));
        Assert.That(plan.Spawns, Is.EqualTo(new[] { Spawn(3, Bow) }));
    }

    [TestCase(5u, 0u, true)]
    [TestCase(5u, 7u, false, Description = "another item")]
    [TestCase(5u, 6u, false, Description = "the same")]
    public void ANewerClientTakesItemsAway(uint mainHand, uint offHand, bool isTaken)
    {
        EquipmentSet[] known = [new(1, new EquipmentItems(5, 6, 0))];
        Assert.That(EquipmentPlan.Find([new(1, new EquipmentItems(mainHand, offHand, 0))], known, [], Mangos).OnlyTakesItems(known), Is.EqualTo(isTaken));
    }

    [Test]
    public void ARowOfTheSpawnWithMoreThanItsEquipmentStays()
    {
        var locked = new SpawnEquipment(1, new HeldSet(Axe), IsLocked: true);
        Assert.That(EquipmentPlan.Find([new(1, Sword), new(2, Axe)], [new(7, Axe)], [locked, Spawn(2, Axe)], Mangos).Spawns, Is.Empty);
        // what the entry gets does not reach a spawn with its own
        var own = new SpawnEquipment(1, new HeldSet(Axe), IsOwn: true);
        Assert.That(EquipmentPlan.Find([new(1, Sword)], [], [own], Mangos).Spawns.Single().Held, Is.EqualTo(new HeldSet(Sword)));
    }

    [TestCase(3, true)]
    [TestCase(2, false, Description = "too few to say that the set of the entry is wrong")]
    public void TheOnlySetIsCorrectedWhenNobodyHasIt(int seen, bool isCorrected)
    {
        var plan = EquipmentPlan.Find([.. System.Linq.Enumerable.Range(1, seen).Select(i => new SeenHands((uint)i, Sword))], [new(1, Axe)], [Spawn(1, Axe), Spawn(2, Nothing)], Trinity);
        Assert.That(plan.Correction, Is.EqualTo(isCorrected ? Sword : (EquipmentItems?)null));
        if (isCorrected)
            Assert.That(plan.Spawns, Is.EqualTo(new[] { Spawn(2, Sword) }), "the spawn with the old set has the right one then");
    }
}
