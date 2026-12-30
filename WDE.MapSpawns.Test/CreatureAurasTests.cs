using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.MapSpawns.Models;

namespace WDE.MapSpawns.Test;

public class CreatureAurasTests
{
    private const uint PermanentFeignDeath = 29266, FeignDeath = 5384, Smoke = 100;

    private static CreatureAuras Of(string? auras, GameDefines.UnitFlags2 flags = 0)
    {
        var spells = Substitute.For<ISpellService>();
        spells.Exists(FeignDeath).Returns(true);
        spells.Exists(Smoke).Returns(true);
        spells.GetSpellEffectsCount(Arg.Any<uint>()).Returns(2);
        spells.GetSpellAuraType(FeignDeath, 1).Returns(SpellAuraType.FeignDeath);
        var addon = Substitute.For<IBaseCreatureAddon>();
        addon.Auras.Returns(auras);
        return CreatureAuras.Of(spells, new AbstractCreatureTemplate { UnitFlags2 = flags }, addon);
    }

    [TestCase(null, new uint[0])]
    [TestCase("", new uint[0])]
    [TestCase(" 100  29266 100 x 0", new[] { Smoke, PermanentFeignDeath })]
    public void TheSpellsAreReadOnce(string? auras, uint[] spells) => Assert.That(Of(auras).Spells, Is.EqualTo(spells));

    [TestCase("100 5384", true)]
    [TestCase("100 29266", true, Description = "the client data doesn't tell")]
    [TestCase("100", false)]
    [TestCase("5", false, Description = "not a spell of this client")]
    public void SomeAurasMakeItLieDead(string auras, bool liesDead) => Assert.That(Of(auras).LiesDead, Is.EqualTo(liesDead));

    [Test]
    public void SoDoesTheFlag() => Assert.That(Of(null, GameDefines.UnitFlags2.FeignDeath).LiesDead);
}
