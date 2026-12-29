using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Extractors;

namespace WDE.PacketViewer.Test.Extraction;

public class CreatureAddonExtractorTests
{
    [Test]
    public void ManySpawnsWithTheSameChangeAreOne()
    {
        (uint Guid, string Change)[] changes = [(1, "kneel"), (2, "aura"), (3, "kneel"), (4, "aura"), (5, "aura")];
        var together = CreatureAddonExtractor.ManyTogether(changes, c => c.Change).Select(t => t.Select(c => c.Guid).ToArray());
        Assert.That(together, Is.EqualTo(new uint[][] { [1], [3], [2, 4, 5] }));
    }
}
