extern alias parser;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.SniffRenderer.Rendering;
using Written = parser::WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

public class ReplayJournalTests
{
    private static ReplayJournal Journal(SniffReplay replay) =>
        new(replay, new ReplayNames(replay, Substitute.For<ICachedDatabaseProvider>(), Substitute.For<ISpellService>(), null));

    [Test]
    public void TellsWhatHappenedInTheOrderOfTime()
    {
        var wolf = SniffPackets.Creature(299, 5);
        var replay = new SniffPackets()
            .Create(0, wolf, 100, 100, 10)
            .Add(3000, p => p.Chat = new Written.PacketChat { Sender = wolf, Text = "Woof" })
            .Add(1000, p => p.ClientUseGameObject = new Written.PacketClientUseGameObject { GameObject = wolf })
            .Add(2000, p => p.SpellStart = new Written.PacketSpellStart { Data = new Written.PacketSpellData { Caster = wolf, Spell = 133 } })
            .Build();
        var journal = Journal(replay);

        Assert.That(Enumerable.Range(0, journal.Count).Select(i => (journal[i].Time, journal[i].Packet, journal[i].Kind)), Is.EqualTo(new[]
        {
            (1000L, 2, JournalLineKind.Player), (2000L, 3, JournalLineKind.Cast), (3000L, 1, JournalLineKind.Speech)
        }));
        Assert.That(journal.GetText(1), Is.EqualTo("unknown (299) casts Spell 133 (133)"));
        Assert.That(journal.GetText(2), Is.EqualTo("unknown (299): Woof"));
        Assert.That((journal.LastUntil(999), journal.LastUntil(2500)), Is.EqualTo((-1, 1)));
    }

    [Test]
    public void AnItemOfALootIsToldOnce()
    {
        var wolf = SniffPackets.Creature(299, 5);
        var replay = new SniffPackets()
            .Create(0, wolf, 100, 100, 10)
            .Add(1000, p =>
            {
                p.LootResponse = new Written.PacketLootResponse { Owner = wolf };
                p.LootResponse.Items.Add(new Written.LootItem { Item = 50, Quantity = 1 });
            })
            .Add(1500, p => p.ItemPushResult = new Written.PacketItemPushResult { Item = 50, Count = 1 })
            .Add(2000, p => p.ItemPushResult = new Written.PacketItemPushResult { Item = 60, Count = 2 })
            .Add(3000, p => p.ExperienceGain = new Written.PacketExperienceGain { Victim = wolf, Amount = 30 })
            .Build();
        var journal = Journal(replay);

        Assert.That(Enumerable.Range(0, journal.Count).Select(journal.GetText), Is.EqualTo(new[]
        {
            "Loot of unknown (299): item (50)", "Got item (60) x2", "30 experience for unknown (299)"
        }));
    }

    [Test]
    public void OnlyTheLinesWhichAreSeenAreLookedFor()
    {
        var layout = new ChatLineLayout();
        layout.Reset(2);
        layout.Extend(9, line => line % 2 == 0, line => line); // lines 2, 4, 6, 8 of the same heights
        Assert.That((layout.Count, layout.Height), Is.EqualTo((4, 20f)));
        Assert.That((layout.TopOf(0), layout.TopOf(2), layout.BottomOf(2)), Is.EqualTo((0f, 6f, 12f)));
        Assert.That((layout.RowAt(0), layout.RowAt(1), layout.RowAt(2), layout.RowAt(11), layout.RowAt(20)), Is.EqualTo((0, 0, 1, 2, 4)));
        Assert.That((layout.LastRowUntil(1), layout.LastRowUntil(5), layout.LastRowUntil(6)), Is.EqualTo((-1, 1, 2)));

        layout.Extend(10, _ => true, _ => 1);
        Assert.That((layout.LineAt(4), layout.Height), Is.EqualTo((10, 21f)));
    }
}
