using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class CoreSpellScriptsTests
{
    private const uint Dummy = 1, Growth = 2;

    [TestCase(Dummy, true)]
    [TestCase(9u, false, Description = "another spell has a script")]
    public async Task TheScriptOfTheHitDoesIt(uint scripted, bool isOfCore)
    {
        var script = Substitute.For<ISpellScriptName>();
        script.ScriptName.Returns("spell_freya_dummy");
        var database = Substitute.For<IDatabaseProvider>();
        database.GetSpellScriptNames(Arg.Any<int>()).Returns([]);
        database.GetSpellScriptNames((int)scripted).Returns([script]);
        var record = new AmbientRecord { Entry = 1 };
        record.Answers = new System.Collections.Generic.Dictionary<uint, AmbientAnswer>
        {
            [Growth] = new(new SpellReaction(Growth, Dummy, new TimeRange(0, 100), 5, HitSource.Creature, 5, 5), new AmbientObservation())
        };
        await CoreSpellScripts.TakeOut([record], database);
        Assert.That((record.AnswersOfCore.Count, record.Answers.Count), Is.EqualTo(isOfCore ? (1, 0) : (0, 1)));
    }
}
