extern alias parser;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.ViewModels;
using WowPacketParser.Proto;
using WowPacketParser.Proto.Processing;
using Written = parser::WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

/// <summary>Names in the packet list.</summary>
public class PacketObjectNamesTests
{
    private sealed class Reader(PacketObjectNames names) : IPacketProcessor<bool>
    {
        public void Initialize(ulong gameBuild) { }

        public bool Process(ref readonly PacketHolder packet)
        {
            names.Learn(in packet);
            return true;
        }
    }

    private static PacketObjectNames Read(SniffPackets sniff)
    {
        var names = new PacketObjectNames(Substitute.For<ICachedDatabaseProvider>());
        sniff.Feed(new Reader(names));
        return names;
    }

    private static readonly UniversalGuid Creature = new() { Type = UniversalHighGuid.Creature, Entry = 45417 };

    [Test]
    public void WhoSpeaksIsNamed()
    {
        var sniff = new SniffPackets().Add(0, p => p.Chat = new Written.PacketChat { Sender = SniffPackets.Creature(45417, 1), SenderName = "Fiona", Text = "Hi" });

        Assert.That(Read(sniff).NameOf(Creature, 45417), Is.EqualTo("Fiona"));
        Assert.That(Read(sniff).NameOf(Creature, 1), Is.Null);
    }

    [Test]
    public void TheAnswerOfTheServerIsBetterThanTheNameInALine()
    {
        var sniff = new SniffPackets()
            .Add(0, p => p.QueryCreatureResponse = new Written.PacketQueryCreatureResponse { Entry = 45417, Name = "Fiona", HasData = true })
            .Add(1, p => p.Chat = new Written.PacketChat { Sender = SniffPackets.Creature(45417, 1), SenderName = "Somebody", Text = "Hi" });

        Assert.That(Read(sniff).NameOf(Creature, 45417), Is.EqualTo("Fiona"));
    }

    [Test]
    public void QuestsOfAGossipAreNamed()
    {
        var gossip = new Written.PacketGossipMessage();
        gossip.Quests.Add(new Written.GossipQuestOption { QuestId = 27373, Title = "Onward" });

        Assert.That(Read(new SniffPackets().Add(0, p => p.GossipMessage = gossip)).NameOfQuest(27373), Is.EqualTo("Onward"));
    }
}
