using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class CreatureAddonExtractorTests
{
    /// <summary>The emote state 51 of the Snowplain Shamans 27279 stands for the emotes which they play one by one.</summary>
    [TestCase(20, true)]
    [TestCase(1, false)]
    public void WithoutItsEmoteStateItNeedsAScript(int emotes, bool isTold)
    {
        var info = new SniffObjectInfo();
        for (int i = 0; i < emotes; ++i)
            info.EventCounts.Increase(SniffEventType.Emote);
        var unit = new SniffedObject { Guid = default, GuidString = "", Map = 0, Sightings = { new Sighting(0, info) } };
        Assert.That(CreatureAddonExtractor.NoteOfPlayedEmotes([unit]), isTold ? Does.Contain("20 times") : Is.Null);
    }

    [Test]
    public void ManySpawnsWithTheSameChangeAreOne()
    {
        (uint Guid, string Change)[] changes = [(1, "kneel"), (2, "aura"), (3, "kneel"), (4, "aura"), (5, "aura")];
        var together = CreatureAddonExtractor.ManyTogether(changes, c => c.Change).Select(t => t.Select(c => c.Guid).ToArray());
        Assert.That(together, Is.EqualTo(new uint[][] { [1], [3], [2, 4, 5] }));
    }
}
