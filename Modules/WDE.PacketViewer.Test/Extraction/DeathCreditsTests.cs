using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class DeathCreditsTests
{
    private const uint Rider = 34160, Pilot = 34163, Bunny = 34176, Quest = 13853;
    private const int Step = 10000;

    private static SniffEvent Credit(int timeMs) => new() { Packet = timeMs, TimeMs = timeMs, Type = SniffEventType.QuestKillCredit, Id = Bunny, Quest = Quest };

    private static SniffEvent Death(int timeMs, uint entry = Rider) => new()
        { Packet = timeMs, TimeMs = timeMs, Type = SniffEventType.Death, Guid = $"{entry}:{timeMs}", Entry = entry, ObjectType = UniversalHighGuid.Creature };

    private static List<DeathCredit> Find(IEnumerable<SniffEvent> events, Func<uint, uint, bool>? countsFor = null, bool isOfSpell = false) =>
        new DeathCredits([[.. events.OrderBy(e => e.TimeMs)]], (_, _) => isOfSpell, countsFor ?? ((_, _) => false)).Find();

    private static IEnumerable<SniffEvent> Kills(int count, int deathAfterMs = 500) => Enumerable.Range(1, count).SelectMany(i => new[] { Credit(i * Step), Death(i * Step + deathAfterMs) });

    [TestCase(3, 500, 3, Description = "the update with the death comes later")]
    [TestCase(3, 0, 3)]
    [TestCase(3, 3000, 0)]
    [TestCase(1, 0, 0, Description = "one can be chance")]
    public void WhoDiesWithTheCreditGivesIt(int kills, int deathAfterMs, int expected)
    {
        var found = Find(Kills(kills, deathAfterMs).Append(Death(Step + 1, Pilot)));
        Assert.That(found.Select(f => (f.Entry, f.Credit, f.Quest, f.Deaths.Count)), Is.EqualTo(expected == 0 ? [] : new[] { (Rider, Bunny, (uint?)Quest, expected) }));
    }

    [Test]
    public void SeveralEntriesCanCount()
    {
        var others = Enumerable.Range(5, 2).SelectMany(i => new[] { Credit(i * Step), Death(i * Step, Pilot) });
        Assert.That(Find(Kills(3).Concat(others)).Select(f => (f.Entry, f.Deaths.Count)), Is.EqualTo(new[] { (Rider, 3), (Pilot, 2) }));
    }

    /// <summary>A script can give the credit only sometimes, a template gives it each time.</summary>
    [Test]
    public void DeathsWithoutACreditAreCounted()
    {
        var silent = new[] { Death(Step + Step / 2), Death(2 * Step + Step / 2), Death(4 * Step), Death(2 * Step + 3000, Pilot) };
        Assert.That(Find(Kills(3).Concat(silent)).Single().Uncredited, Is.EqualTo(2), "nobody knows if the quest was still open after the last credit");
        Assert.That(Find(Kills(3)).Single().Uncredited, Is.Zero);
    }

    [Test]
    public void InABattleSomebodyAlwaysDies()
    {
        // (one each half a second, and the credits are for something else)
        var battle = Enumerable.Range(1, 200).Select(i => Death(i * 500));
        Assert.That(Find(Enumerable.Range(1, 5).Select(i => Credit(i * Step)).Concat(battle)), Is.Empty);
    }

    [Test]
    public void TheVictimOfTheCreditIsNoGuess()
    {
        var credit = Credit(Step);
        (credit.Guid, credit.Entry, credit.ObjectType) = ($"{Rider}:{Step}", Rider, UniversalHighGuid.Creature);
        var found = Find([credit, Death(Step), Death(Step, Pilot)]).Single();
        Assert.That((found.Entry, found.IsNamed), Is.EqualTo((Rider, true)));
    }

    [Test]
    public void WhoBecomesTheWantedCreatureDiesAsThatOne()
    {
        var changes = Enumerable.Range(1, 3).Select(i => new SniffEvent { TimeMs = i * Step - 100, Type = SniffEventType.EntryChanged, Guid = $"{Rider}:{i * Step + 500}", Entry = Rider, Id = Bunny });
        Assert.That(Find(Kills(3).Concat(changes)), Is.Empty);
    }

    [Test]
    public void AFewOfManyCreditsAreChance() =>
        Assert.That(Find(Kills(2).Concat(Enumerable.Range(3, 20).Select(i => Credit(i * Step)))), Is.Empty);

    [Test]
    public void WhatIsKnownIsLeftOut()
    {
        Assert.That(Find(Kills(3), (entry, credit) => entry == Rider && credit == Bunny), Is.Empty, "the template has it");
        Assert.That(Find(Kills(3), isOfSpell: true), Is.Empty, "a spell gives it");
        Assert.That(Find(Kills(3).Concat(Enumerable.Range(1, 3).Select(i => Death(i * Step, Bunny)))), Is.Empty, "the one which the quest wants died");
    }
}
