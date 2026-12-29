using NUnit.Framework;
using WDE.PacketViewer.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class VirtualItemFieldsTests
{
    [TestCase(19865u, " + 1", " + 2", Description = "6.1.2: only the items")]
    [TestCase(20173u, " + 2", " + 4", Description = "6.2.0: each one with its appearance")]
    public void TheOffHandIsBehindTheAppearance(ulong build, string offHand, string ranged)
    {
        var fields = new UpdateValues().GetVirtualItemFields(build);
        Assert.That((fields.OffHand, fields.Ranged), Is.EqualTo((UpdateFields.UnitVirtualItem + offHand, UpdateFields.UnitVirtualItem + ranged)));
    }
}
