using NUnit.Framework;
using WDE.PacketViewer.Processing.Processors.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Utils;

public class QuestStartersTests
{
    private const uint Quest = 25473;
    private static readonly UniversalGuid Dampwick = new() { Entry = 34872, Type = UniversalHighGuid.Creature };

    [Test]
    public void AnAutomaticQuestIsAcceptedOnceAndHasTheGiverOfItsWindow()
    {
        var quests = new QuestStarters();
        Offer(quests, false);
        Assert.That(quests.Accept(Quest, default, out var giver));
        Assert.That(giver?.Entry, Is.EqualTo(Dampwick.Entry));
        Assert.That(quests.Accept(Quest, default, out _), Is.False, "the window is closed once more");
    }

    [Test]
    public void TheWindowGivesAnAutomaticQuest()
    {
        var quests = new QuestStarters();
        Assert.That(Offer(quests, true));
        Assert.That(Offer(quests, true), Is.False, "the window is opened once more");
        Assert.That(quests.Accept(Quest, Dampwick, out _), Is.False, "the client only confirms it");
        Assert.That(quests.Accept(Quest, Dampwick, out _), "given up and taken again");
    }

    private static bool Offer(QuestStarters quests, bool isAutomatic)
    {
        var window = new PacketQuestGiverQuestDetails { QuestId = Quest, QuestGiver = Dampwick, AutoAccept = isAutomatic };
        return quests.Offered(in window);
    }

    [Test]
    public void AQuestCanBeAcceptedAgain()
    {
        var quests = new QuestStarters();
        for (int i = 0; i < 2; ++i)
        {
            Assert.That(quests.Accept(Quest, Dampwick, out var giver));
            Assert.That(giver?.Entry, Is.EqualTo(Dampwick.Entry));
        }
    }

    [Test]
    public void TheGiverCanBeUnknown()
    {
        Assert.That(new QuestStarters().Accept(Quest, default, out var giver));
        Assert.That(giver, Is.Null);
    }
}
