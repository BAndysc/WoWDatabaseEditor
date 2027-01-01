extern alias parser;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.SniffRenderer.Rendering;
using Written = parser::WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

public class ReplayQuestMessagesTests
{
    private const uint Quest = 25945;
    private const uint Wolf = 299;
    private const int Pelt = 50;

    private static (long, string, bool)[] Messages(SniffReplay replay)
    {
        var names = new ReplayNames(replay, Substitute.For<ICachedDatabaseProvider>(), Substitute.For<ISpellService>(), null);
        return new ReplayQuestMessages(replay, names).Messages.Select(m => (m.Time, m.Text, m.IsDone)).ToArray();
    }

    private static SniffPackets Sniff(params Written.QueryQuestObjective[] objectives) => new SniffPackets()
        .Create(0, SniffPackets.Creature(Wolf, 5), 100, 100, 10)
        .Add(100, p =>
        {
            p.QueryQuestResponse = new Written.PacketQueryQuestResponse { QuestId = Quest, Title = "Wolves" };
            p.QueryQuestResponse.Objectives.AddRange(objectives);
        })
        .Add(200, p => p.QueryCreatureResponse = new Written.PacketQueryCreatureResponse { Entry = Wolf, Name = "Wolf", HasData = true });

    private static void Accept(Written.PacketHolder p) =>
        p.QuestGiverAcceptQuest = new Written.PacketQuestGiverAcceptQuest { QuestId = Quest };

    private static void Credit(Written.PacketHolder p, uint count) =>
        p.QuestAddKillCredit = new Written.PacketQuestAddKillCredit { QuestId = Quest, KillCredit = Wolf, Count = count, RequiredCount = 2 };

    private static void Item(Written.PacketHolder p, uint inInventory) =>
        p.ItemPushResult = new Written.PacketItemPushResult { Item = Pelt, Count = 1, InInventory = inInventory };

    [Test]
    public void KillsAreCounted()
    {
        var replay = Sniff().Add(1000, Accept).Add(2000, p => Credit(p, 1)).Add(3000, p => Credit(p, 2)).Build();

        Assert.That(Messages(replay), Is.EqualTo(new[]
        {
            (1000L, "Quest accepted: Wolves", false), (2000L, "Wolf slain: 1/2", false), (3000L, "Wolf slain: 2/2", true)
        }));
    }

    [Test]
    public void TheTextOfTheObjectiveIsUsed()
    {
        var replay = Sniff(new Written.QueryQuestObjective { ObjectId = (int)Wolf, Amount = 2, Description = "Wolves scared" })
            .Add(2000, p => Credit(p, 1))
            .Build();

        Assert.That(Messages(replay), Is.EqualTo(new[] { (2000L, "Wolves scared: 1/2", false) }));
    }

    [Test]
    public void ACreditWithoutAnEntryIsThePlaceOfTheQuest()
    {
        var replay = Sniff().Add(2000, p => p.QuestAddKillCredit = new Written.PacketQuestAddKillCredit { QuestId = Quest, KillCredit = uint.MaxValue }).Build();

        Assert.That(Messages(replay).Single().Item2, Does.Contain("Wolves").And.Not.Contain($"{uint.MaxValue}").And.Not.Contain("slain"));
    }

    [Test]
    public void ItemsOfAQuestAreCountedUntilThereAreEnough()
    {
        var replay = Sniff(new Written.QueryQuestObjective { Type = 1, ObjectId = Pelt, Amount = 2, Description = "Pelt" })
            .Add(500, p => Item(p, 1)) // before the quest
            .Add(1000, Accept)
            .Add(2000, p => Item(p, 1))
            .Add(3000, p => Item(p, 2))
            .Add(4000, p => Item(p, 3))
            .Build();

        Assert.That(Messages(replay), Is.EqualTo(new[]
        {
            (1000L, "Quest accepted: Wolves", false), (2000L, "Pelt: 1/2", false), (3000L, "Pelt: 2/2", true)
        }));
    }
}
