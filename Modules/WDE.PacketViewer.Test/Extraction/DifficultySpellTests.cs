using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;

namespace WDE.PacketViewer.Test.Extraction;

public class DifficultySpellTests
{
    private const uint Bolt = 48698;

    [TestCase(true, DungeonModes.Dungeons, Description = "the core chooses the one of the difficulty for it")]
    [TestCase(false, DungeonModes.Heroic, Description = "nobody saw what it does in the others")]
    public void ASpellWithOneForEachDifficultyIsForAllOfThem(bool isOfDifficulty, DungeonModes modes)
    {
        var fight = new Fight { Guid = "boss", FirstPacket = 1, StartMs = 0, SeenFromMs = 0, EndMs = 9000, Mode = DungeonModes.Heroic };
        fight.Casts.Add(new FightCast(Bolt, 3000, 3, 100, false, IsOfDifficulty: isOfDifficulty));
        var record = new CombatRecord { Entry = 26554 };
        record.Fights.Add(fight);
        Assert.That(record.ModesOf(Bolt), Is.EqualTo(modes));
    }
}
