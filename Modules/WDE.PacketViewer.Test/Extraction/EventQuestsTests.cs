using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.GameEvents;
using WDE.QueryGenerators.Base;

namespace WDE.PacketViewer.Test.Extraction;

public class EventQuestsTests
{
    private const ushort Midsummer = 1, WinterVeil = 2;
    private const int OfMidsummer = -369, OfHolidays = -22;
    private const uint MidsummerQuest = 100, VeilQuest = 200, NewQuest = 300, Giver = 7;

    private static readonly EventQuests Quests = new([
        new GameEventQuest(Midsummer, MidsummerQuest, QuestRelationObjectType.Creature, Giver),
        new GameEventQuest(Midsummer, MidsummerQuest + 1, QuestRelationObjectType.Creature, Giver),
        new GameEventQuest(WinterVeil, VeilQuest, QuestRelationObjectType.GameObject, null)
    ], quest => quest == MidsummerQuest ? OfMidsummer : OfHolidays);

    [Test]
    public void AKnownQuestHasItsEvent() => Assert.That(Quests.Find(VeilQuest, OfHolidays, []), Is.EqualTo(WinterVeil));

    [Test]
    public void TheCategoryDecidesForSomebodyWhoIsThereOnManyHolidays()
    {
        Assert.That(Quests.Find(NewQuest, OfMidsummer, [(short)Midsummer, (short)WinterVeil]), Is.EqualTo(Midsummer));
        Assert.That(Quests.Find(NewQuest, OfHolidays, [(short)Midsummer, (short)WinterVeil]), Is.Null);
    }

    [Test]
    public void WhoIsThereForOneHolidayHasItsQuests() => Assert.That(Quests.Find(NewQuest, 1, [(short)WinterVeil]), Is.EqualTo(WinterVeil));

    [Test]
    public void WhoIsAlwaysThereCanHaveUsualQuests()
    {
        Assert.That(Quests.Find(NewQuest, OfMidsummer, []), Is.Null);
        Assert.That(Quests.Find(NewQuest, OfMidsummer, [-(short)Midsummer]), Is.Null, "away during the event");
    }

    [Test]
    public void OnlyNamedStartersAreKnown()
    {
        Assert.That(Quests.StartersOf(MidsummerQuest), Is.EqualTo(new[] { new QuestGiver(QuestRelationObjectType.Creature, Giver) }));
        Assert.That(Quests.StartersOf(VeilQuest), Is.Empty);
    }
}
