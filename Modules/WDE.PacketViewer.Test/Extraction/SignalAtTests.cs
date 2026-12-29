using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class SignalAtTests
{
    private const uint Pulse = 71452;
    private const long Begin = 60000;

    private static SniffEvent Hit(long time, string target) => new() { Packet = (int)time, TimeMs = time, Type = SniffEventType.SpellCast, Guid = "hero", Spell = Pulse, Targets = [target] };

    [TestCase(Begin - 100, "damsel", true)]
    [TestCase(Begin + 20, "damsel", true, Description = "the packet of the hit comes last")]
    [TestCase(Begin - 3000, "damsel", false, Description = "long before")]
    [TestCase(Begin - 100, "rat", false, Description = "somebody else")]
    public void AScriptedSpellWhichHitsAnActorBeginsTheScene(long time, string target, bool isSignal) =>
        Assert.That(SignalOf(Hit(time, target))?.Spell, Is.EqualTo(isSignal ? Pulse : (uint?)null));

    [Test]
    public void AHitWhichComesAgainAndAgainBeginsNothing() =>
        Assert.That(SignalOf(Hit(Begin - 3100, "damsel"), Hit(Begin - 100, "damsel")), Is.Null);

    private static SeenHits.Signal? SignalOf(params SniffEvent[] hits)
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Pulse).Returns(true);
        spells.GetSpellEffectsCount(Pulse).Returns(1);
        spells.GetSpellEffectType(Pulse, 0).Returns(SpellEffectType.Dummy);
        return new SeenHits([hits]).SignalAt(0, ["damsel"], Begin, spells);
    }
}
