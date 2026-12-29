using System;
using NSubstitute;
using NUnit.Framework;
using WDE.PacketViewer.Processing.Processors.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Utils;

public class SpellCastProcessorTests
{
    [TestCase(0, true)]
    [TestCase(1, true, Description = "the next millisecond")]
    [TestCase(-1, true, Description = "the packets came in the wrong order")]
    [TestCase(1500, false, Description = "it has a cast bar")]
    public void AnInstantCastEndsWhereItBegins(int endAfterMs, bool isInstant)
    {
        var begin = new DateTime(2018, 2, 25, 23, 45, 20);
        var casts = Substitute.For<ISpellCastProcessor>();
        casts.GetSpellGoTime(Arg.Any<UniversalGuid?>()).Returns(begin.AddMilliseconds(endAfterMs));
        Assert.That(casts.HasFinishedCastingAt(null, begin), Is.EqualTo(isInstant));
    }
}
