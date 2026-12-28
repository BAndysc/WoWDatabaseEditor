using NUnit.Framework;
using WDE.PacketViewer.Extraction;

namespace WDE.PacketViewer.Test.Extraction;

public class SniffAgeTests
{
    private const int EasternKingdoms = 0, Outland = 530, Northrend = 571;

    [TestCase(7u, 3u, EasternKingdoms, ExpectedResult = true)]
    [TestCase(3u, 4u, EasternKingdoms, ExpectedResult = true, Description = "an old sniff for a newer core")]
    [TestCase(7u, 3u, Northrend, ExpectedResult = false)]
    [TestCase(7u, 3u, Outland, ExpectedResult = false)]
    [TestCase(3u, 2u, EasternKingdoms, ExpectedResult = false)]
    [TestCase(7u, 4u, EasternKingdoms, ExpectedResult = false)]
    [TestCase(0u, 3u, EasternKingdoms, ExpectedResult = false, Description = "not known")]
    public bool CataclysmChangedTheOldWorld(uint client, uint core, int map) => new SniffAge(client, core).IsOtherWorld(map);
}
