using NUnit.Framework;
using System.Numerics;
using WDE.PacketViewer.Extraction.Movement;

namespace WDE.PacketViewer.Test.Extraction;

public class WalkedSpawnsTests
{
    [TestCase(0.1f, false, Description = "the same spot: added twice")]
    [TestCase(2, true)]
    [TestCase(40, false, Description = "somewhere else on the path: added for each place where it was seen")]
    public void WhoStandsBesideTheWalkerIsNoDouble(float yards, bool isCompanion) =>
        Assert.That(WalkedSpawns.AreSideBySide(new Vector3(10, 10, 0), new Vector3(10 + yards, 10, 0)), Is.EqualTo(isCompanion));
}
