using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction;

namespace WDE.PacketViewer.Test.Extraction;

public class InvisibilityDetectionTests
{
    private const uint Hides = 60190, Detects = 60194, DetectsOther = 60197, Harmless = 5;
    private const uint Type = 7, OtherType = 8;

    private static IDbcSpellService Spells()
    {
        var spells = Substitute.For<IDbcSpellService>();
        Add(Hides, SpellAuraType.ModInvisibility, Type);
        Add(Detects, SpellAuraType.ModInvisibilityDetect, Type);
        Add(DetectsOther, SpellAuraType.ModInvisibilityDetect, OtherType);
        Add(Harmless, SpellAuraType.Dummy, Type);
        return spells;

        void Add(uint spell, SpellAuraType aura, uint type)
        {
            spells.Exists(spell).Returns(true);
            spells.GetSpellEffectsCount(spell).Returns(1);
            spells.GetSpellAuraType(spell, 0).Returns(aura);
            spells.GetSpellEffectMiscValueA(spell, 0).Returns(type);
        }
    }

    [TestCase(Hides, null, true)]
    [TestCase(Hides, DetectsOther, true)]
    [TestCase(Hides, Detects, false)]
    [TestCase(Harmless, null, false)]
    public async Task WhoHidesNeedsPlayersWhoDetectIt(uint aura, uint? ofArea, bool isDoubtful)
    {
        const int area = 1;
        var rows = ofArea is { } spell ? DbScriptSceneReaderTests.Table([spell, area]) : EmptyDatabaseSelectResult.Instance;
        var executor = Substitute.For<IMySqlExecutor>();
        executor.ExecuteSelectSql(Arg.Any<string>()).Returns(rows);
        Assert.That(await new InvisibilityDetection(Spells(), executor).DoubtOf([], [], [aura]) != null, Is.EqualTo(isDoubtful));
    }
}
