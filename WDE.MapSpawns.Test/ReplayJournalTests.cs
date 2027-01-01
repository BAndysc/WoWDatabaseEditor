extern alias parser;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing;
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
        Assert.That(journal.GetText(1), Is.EqualTo("Creature 299 casts Spell 133 (133)"));
        Assert.That(journal.GetText(2), Is.EqualTo("Creature 299: Woof"));
        Assert.That((journal.LastUntil(999), journal.LastUntil(2500)), Is.EqualTo((-1, 1)));
    }

    [Test]
    public void WhoBecomesAnotherCreatureHasItsNameFromThenOn()
    {
        var construct = SniffPackets.Creature(43984, 5);
        Written.PacketUpdateObject Entry(int entry) => new()
        {
            Updated = { new Written.UpdateObject { Guid = construct, Values = new() { Legacy = new() { Ints = { ["OBJECT_FIELD_ENTRY"] = entry } } } } }
        };
        var replay = new SniffPackets()
            .Create(0, construct, 100, 100, 10)
            .Add(500, p => p.UpdateObject = Entry(43984)) // nothing new
            .Add(1000, p => p.Chat = new Written.PacketChat { Sender = construct, Text = "Off" })
            .Add(2000, p => p.UpdateObject = Entry(43996))
            .Add(3000, p => p.Chat = new Written.PacketChat { Sender = construct, Text = "On" })
            .Build();
        var journal = Journal(replay);
        var guid = replay.AllObjects.Keys.Single();

        Assert.That(new long[] { 0, 1999, 2000, 9000 }.Select(time => replay.GetEntry(guid, time)), Is.EqualTo(new[] { 43984u, 43984u, 43996u, 43996u }));
        Assert.That(Enumerable.Range(0, journal.Count).Select(journal.GetText), Is.EqualTo(new[]
        {
            "Creature 43984: Off", "Creature 43984 becomes Creature 43996", "Creature 43996: On"
        }));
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
                p.LootResponse.Items.Add(new Written.LootItem { Item = 50, Quantity = 2, ListId = 1 });
            })
            .Add(1500, p => p.ItemPushResult = new Written.PacketItemPushResult { Item = 50, Count = 1 })
            .Add(2000, p => p.ItemPushResult = new Written.PacketItemPushResult { Item = 60, Count = 2 })
            .Add(3000, p => p.ExperienceGain = new Written.PacketExperienceGain { Victim = wolf, Amount = 30 })
            .Build();
        var journal = Journal(replay);

        Assert.That(Enumerable.Range(0, journal.Count).Select(journal.GetText), Is.EqualTo(new[]
        {
            "Loot of Creature 299: item (50) x3", "Got item (60) x2", "30 experience for Creature 299"
        }));
    }

    [Test]
    public void WhatAVendorSellsIsTold()
    {
        var vendor = SniffPackets.Creature(66, 5);
        var replay = new SniffPackets()
            .Create(0, vendor, 100, 100, 10)
            .Add(1000, p =>
            {
                p.VendorInventory = new Written.PacketVendorInventory { Entry = 66 };
                p.VendorInventory.Items.Add(new Written.VendorItem { Item = 50, Type = 1 });
                p.VendorInventory.Items.Add(new Written.VendorItem { Item = 51, Type = 1, MaxCount = 3 });
                p.VendorInventory.Items.Add(new Written.VendorItem { Item = 390, Type = 2, MaxCount = 100 });
            })
            .Build();
        var journal = Journal(replay);

        Assert.That(journal[0].Actor.Entry, Is.EqualTo(66));
        Assert.That(journal.GetText(0), Is.EqualTo("Creature 66 (66) sells: item (50), item (51), only 3, currency (390) x100"));
    }

    [Test]
    public void TeleportsAreTold()
    {
        var player = SniffPackets.Player(1);
        var replay = new SniffPackets()
            .Create(0, SniffPackets.Creature(299, 5), 100, 100, 10)
            .Add(500, p => p.ClientMove = new Written.PacketClientMove { Mover = player, Position = new Written.Vec4 { X = 100, Y = 100, Z = 10 } })
            .Add(1000, p => p.Teleport = new Written.PacketTeleport { Mover = player, Position = new Written.Vec3 { X = 500.25f, Y = 20, Z = 5 } })
            .Add(2000, p => p.Teleport = new Written.PacketTeleport { Mover = player, Position = new Written.Vec3 { X = 1, Y = 2, Z = 3 }, LeavesVehicle = true })
            .Add(3000, p => p.Teleport = new Written.PacketTeleport { Position = new Written.Vec3 { X = 7, Y = 8, Z = 9 }, IsOtherMap = true, Map = 571 })
            .Build();
        var journal = Journal(replay);

        Assert.That(Enumerable.Range(0, journal.Count).Select(journal.GetText), Is.EqualTo(new[] { "Teleported to 500.3 20 5", "Teleported to 7 8 9 on map 571" }));
        var places = replay.AllObjects[replay.PlayerGuid].Position;
        Assert.That((places.GetValueAt(999).X, places.GetValueAt(1000).X), Is.EqualTo((100f, 500.25f)), "nobody goes there");
    }

    [TestCase(false, 110f)]
    [TestCase(true, 100f)]
    public void OthersDontWalkToWhereTheyAreTeleported(bool teleported, float halfway)
    {
        var mage = SniffPackets.Player(2);
        var replay = new SniffPackets()
            .Create(0, mage, 100, 100, 10)
            .Add(1000, p => p.UnitMove = new Written.PacketUnitMove { Mover = mage, Position = new Written.Vec4 { X = 100, Y = 100, Z = 10 } })
            .Add(2000, p => p.UnitMove = new Written.PacketUnitMove { Mover = mage, Position = new Written.Vec4 { X = 120, Y = 100, Z = 10 }, Teleported = teleported })
            .Build();
        var places = replay.AllObjects[replay.AllObjects.Keys.Single()].Position;
        Assert.That(places.GetValueAt(1500).X, Is.EqualTo(halfway).Within(0.5));
        Assert.That(places.GetValueAt(2000).X, Is.EqualTo(120));
    }

    [Test]
    public void NewAreasAndSpellsAreTold()
    {
        var learned = new Written.PacketLearnedSpells { Spells = { 133, 134 } };
        var silent = new Written.PacketLearnedSpells { Spells = { 135 }, IsSilent = true };
        var replay = new SniffPackets()
            .Create(0, SniffPackets.Creature(299, 5), 100, 100, 10)
            .Add(1000, p => p.Exploration = new Written.PacketExploration { Area = 12, Experience = 40 })
            .Add(2000, p => p.LearnedSpells = learned)
            .Add(3000, p => p.LearnedSpells = silent)
            .Build();
        replay.AreaNames[12] = "Elwynn Forest";
        var journal = Journal(replay);

        Assert.That(Enumerable.Range(0, journal.Count).Select(journal.GetText), Is.EqualTo(new[]
        {
            "Discovered Elwynn Forest (12)", "Learned Spell 133 (133)", "Learned Spell 134 (134)"
        }));
    }

    // two lines at once, each with what was sent before it, and a sound of nobody who speaks
    private static SniffPackets TwoLinesAtOnce(Written.UniversalGuid wolf) => new SniffPackets()
        .Create(0, wolf, 100, 100, 10)
        .Add(1000, p => p.PlayObjectSound = new Written.PacketPlayObjectSound { Source = wolf, Sound = 7 })
        .Add(1000, p => p.Chat = new Written.PacketChat { Sender = wolf, Text = "Woof" })
        .Add(1000, p => p.Chat = new Written.PacketChat { Sender = wolf, Text = "Grr" })
        .Add(5000, p => p.PlayObjectSound = new Written.PacketPlayObjectSound { Source = wolf, Sound = 8 })
        .Add(6000, p => p.ClientAreaTrigger = new Written.PacketClientAreaTrigger { AreaTrigger = 9, Enter = true })
        .Add(7000, p => p.UpdateWorldState = new Written.PacketUpdateWorldState { WorldState = new Written.WorldState { Id = 10, Value = 3 } });

    [Test]
    public void AVoiceBelongsToOneLineAndOtherSoundsAreToldAlone()
    {
        var journal = Journal(TwoLinesAtOnce(SniffPackets.Creature(299, 5)).Build());

        Assert.That(Enumerable.Range(0, journal.Count).Select(journal.GetText), Is.EqualTo(new[]
        {
            "Creature 299: Woof [sound 7]", "Creature 299: Grr", "Sound 8 of Creature 299", "Entered area trigger 9", "World state 10 = 3"
        }));
    }

    [Test]
    public void AGossipIsToldWithItsTextAndOptions()
    {
        var npc = SniffPackets.Creature(299, 5);
        Written.PacketGossipMessage Menu(uint menu)
        {
            var shown = new Written.PacketGossipMessage { GossipSource = npc, MenuId = menu, TextId = 70 };
            shown.Options.Add(new Written.GossipMessageOption { OptionIndex = 1, Text = "Who are you?" });
            shown.Quests.Add(new Written.GossipQuestOption { QuestId = 12, Title = "Wolves" });
            return shown;
        }
        var text = new Written.PacketNpcText { Entry = 70 };
        text.Texts.Add(new Written.PacketNpcTextEntry { BroadcastTextId = 900 });
        var replay = new SniffPackets()
            .Create(0, npc, 100, 100, 10)
            .Add(1000, p => p.GossipHello = new Written.PacketGossipHello { GossipSource = npc })
            .Add(1100, p => p.GossipMessage = Menu(8))
            .Add(1200, p => p.GossipMessage = Menu(8)) // the answer of a second click
            .Add(1300, p => p.NpcText = text)
            .Add(1400, p => p.DbReply = new Written.PacketDbReply { BroadcastText = new Written.PacketDbReplyBroadcastText { Id = 900, Text0 = "Greetings!$BSit down.", Emotes = { new Written.BroadcastTextEmote { EmoteId = 3 } } } })
            .Add(2000, p => p.GossipSelect = new Written.PacketGossipSelect { GossipUnit = npc, MenuId = 8, OptionId = 1 })
            .Add(3000, p => p.GossipSelect = new Written.PacketGossipSelect { GossipUnit = npc, MenuId = 9, OptionId = 1 })
            .Build();
        replay.QuestNames[12] = "Wolves";
        var journal = Journal(replay);

        Assert.That(Enumerable.Range(0, journal.Count).Select(journal.GetText), Is.EqualTo(new[]
        {
            "Talked to Creature 299", "Menu 8, text 70: Greetings! Sit down.\n   1: Who are you?\n   Quest Wolves (12)",
            "Selected gossip: Who are you?", "Selected gossip: option 1"
        }));
        Assert.That(replay.AllObjects.Single(o => o.Key.Entry == 299).Value.WindowEmotes.GetValueAt(1400)!.Emotes, Is.EqualTo(new[] { new WindowEmote(3, 0) }), "the text came with the first window");
    }

    [Test]
    public void TheWindowsOfAQuestAreToldAndTheNpcActsInThem()
    {
        var npc = SniffPackets.Creature(299, 5);
        var offer = new Written.PacketQuestGiverQuestDetails { QuestId = 12, QuestGiver = npc };
        offer.Emotes.Add(new Written.QuestEmote { Emote = 1 });
        offer.Emotes.Add(new Written.QuestEmote()); // unused
        offer.Emotes.Add(new Written.QuestEmote { Emote = 25, Delay = 300 });
        var reward = new Written.PacketQuestGiverOfferReward { QuestId = 12, QuestGiver = npc, RewardText = "Well\ndone." };
        var replay = new SniffPackets()
            .Create(0, npc, 100, 100, 10)
            .Add(1000, p => p.QuestGiverQuestDetails = offer)
            .Add(1200, p => p.QuestGiverQuestDetails = offer) // the answer of a second click
            .Add(5000, p => p.QuestGiverRequestItems = new Written.PacketQuestGiverRequestItems { QuestId = 12, QuestGiver = npc, QuestTitle = "Wolves", CompletionText = "Are they dead?", EmoteType = 6 })
            .Add(8000, p => p.QuestGiverOfferReward = reward)
            .Build();
        var journal = Journal(replay);

        Assert.That(Enumerable.Range(0, journal.Count).Select(journal.GetText), Is.EqualTo(new[]
        {
            "Offered quest Wolves (12)", "Asked for quest Wolves (12): Are they dead?", "Reward of quest Wolves (12): Well done."
        }));
        var emotes = replay.AllObjects.Single(o => o.Key.Entry == 299).Value.WindowEmotes;
        Assert.That(emotes.Count, Is.EqualTo(3), "none, two at the offer, one at the question");
        Assert.That(emotes.GetValueAt(1000)!.Emotes, Is.EqualTo(new[] { new WindowEmote(1, 0), new WindowEmote(25, 300) }));
        Assert.That(emotes.GetValueAt(5000)!.Emotes, Is.EqualTo(new[] { new WindowEmote(6, 0) }));
    }

    [Test]
    public void WhoIsNotSeenIsHeard()
    {
        var wolf = SniffPackets.Creature(299, 5);
        var far = SniffPackets.Creature(300, 6);
        SniffPackets Sniff() => new SniffPackets()
            .Add(0, _ => { })
            .Add(1000, p => p.Chat = new Written.PacketChat { Sender = far, SenderName = "Far one", Text = "Ha!" })
            .Add(2000, p => p.Chat = new Written.PacketChat { Sender = wolf, Text = "Here I come" })
            .Create(2100, wolf, 100, 100, 10);
        var replay = Sniff().Build();
        var journal = Journal(replay);

        Assert.That(Enumerable.Range(0, journal.Count).Select(journal.GetText), Is.EqualTo(new[] { "Far one (300): Ha!", "Creature 299: Here I come" }));
        Assert.That(replay.AllObjects.Single().Value.Chats.GetValueAt(2100).Text, Is.EqualTo("Here I come"));
        Assert.That(Sniff().Build(_ => true, guid => guid.Entry == 300).UnseenChats.Count, Is.EqualTo(1), "all of the sniff is replayed: nobody is left out");
        Assert.That(Sniff().Build(number => number < 3, guid => guid.Entry == 300).UnseenChats, Is.Empty);
    }

    [Test]
    public void OneLineOfTwoAtOnceHasTheSound()
    {
        var voices = new ChatEmoteSoundProcessor(Substitute.For<IDatabaseProvider>(), Substitute.For<IParsingSettings>());
        TwoLinesAtOnce(SniffPackets.Creature(299, 5)).Feed(voices);

        uint? VoiceOf(int number) => voices.GetSoundForChat(new WowPacketParser.Proto.PacketBase { Number = number });
        Assert.That((VoiceOf(2), VoiceOf(3)), Is.EqualTo(((uint?)7, (uint?)null)));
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
