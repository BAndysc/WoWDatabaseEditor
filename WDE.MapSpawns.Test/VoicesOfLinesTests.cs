extern alias parser;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Processing;
using WDE.PacketViewer.Processing.Processors;
using WowPacketParser.Proto;
using Written = parser::WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

/// <summary>Which sound of a creature is the voice of its line.</summary>
public class VoicesOfLinesTests
{
    private const uint Voice = 21006, Noise = 847;

    private static readonly Written.UniversalGuid Speaker = SniffPackets.Creature(42965, 1);

    private static SniffPackets Sound(SniffPackets sniff, long time, uint sound) => sniff.Add(time, p => p.PlayObjectSound = new Written.PacketPlayObjectSound { Source = Speaker, Target = Speaker, Sound = sound });
    private static SniffPackets Line(SniffPackets sniff, long time) => sniff.Add(time, p => p.Chat = new Written.PacketChat { Sender = Speaker, Text = "Where is it?" });

    private static ChatEmoteSoundProcessor Read(SniffPackets sniff)
    {
        var processor = new ChatEmoteSoundProcessor(Substitute.For<IDatabaseProvider>(), Substitute.For<IParsingSettings>());
        sniff.Feed(processor);
        return processor;
    }

    [TestCase(0, 594, true)]
    [TestCase(0, 2000, false)]
    [TestCase(100, 0, true)]
    [TestCase(1000, 0, false, Description = "a noise after the line")]
    public void TheVoiceCanComeBeforeTheLine(long sound, long line, bool isVoice)
    {
        var first = sound < line;
        var sniff = first ? Line(Sound(new SniffPackets(), sound, Voice), line) : Sound(Line(new SniffPackets(), line), sound, Voice);
        var processor = Read(sniff);
        Assert.That(processor.GetSoundForChat(new PacketBase { Number = first ? 1 : 0 }), Is.EqualTo(isVoice ? Voice : null));
        Assert.That(processor.IsSoundForChat(new PacketBase { Number = first ? 0 : 1 }), Is.EqualTo(isVoice));
    }

    [Test]
    public void TheOneTogetherWithTheLineIsBetter()
    {
        var processor = Read(Sound(Line(Sound(new SniffPackets(), 0, Noise), 900), 900, Voice));
        Assert.That(processor.GetSoundForChat(new PacketBase { Number = 1 }), Is.EqualTo(Voice));
        Assert.That(processor.IsSoundForChat(new PacketBase { Number = 0 }), Is.False);
    }
}
