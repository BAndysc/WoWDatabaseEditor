using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;

namespace WDE.PacketViewer.Test.Extraction;

public class BuffOfSpawnTests
{
    private const int Minute = 60_000;

    [TestCase(0, 20_000, true)]
    [TestCase(3_000, 20_000, false, Description = "a timer after the spawn casts it")]
    [TestCase(0, 70_000, false, Description = "it was over, and one was still in sight")]
    public void NobodyLivedLongEnoughToCastItAgain(int afterSpawn, int inSight, bool isOnlyOfSpawn)
    {
        var record = new AmbientRecord { Entry = 1 };
        record.SeenFor.AddRange([inSight, 5_000]);
        var buff = new AmbientObservation { Count = 1 };
        buff.AfterSpawn.Add(afterSpawn);
        Assert.That(record.IsOnlyOfSpawn(buff, Minute), Is.EqualTo(isOnlyOfSpawn));
    }
}
