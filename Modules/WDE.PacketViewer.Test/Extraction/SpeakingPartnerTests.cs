using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SpeakingPartnerTests
{
    private const uint Woman = 1, Man = 2, Vendor = 3;

    private static SpeakingPartner? Find(params (uint Entry, long Time)[] lines) => SpeakingPartner.Find(
        [lines.Select(l => new SniffEvent { Type = SniffEventType.Chat, Entry = l.Entry, TimeMs = l.Time, ObjectType = UniversalHighGuid.Creature }).ToList()], Woman, other => other != Vendor);

    [Test]
    public void TheyTalkEachTime() => Assert.That(Find((Man, 0), (Woman, 4000), (Man, 8000), (Woman, 12000), (Man, 90000), (Woman, 95000)), Is.EqualTo(new SpeakingPartner(Man, 3, 3)));

    [Test]
    public void ItSpeaksAloneAsWell() => Assert.That(Find((Man, 0), (Woman, 4000), (Woman, 60000), (Woman, 120000), (Woman, 180000)), Is.Null);

    [Test]
    public void OnceIsChance() => Assert.That(Find((Man, 0), (Woman, 4000)), Is.Null);

    [Test]
    public void NotEveryoneCanSpeakForIt() => Assert.That(Find((Vendor, 0), (Woman, 4000), (Vendor, 60000), (Woman, 64000)), Is.Null);
}
