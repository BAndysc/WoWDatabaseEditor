using System.Collections.Generic;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class ScriptsOfOthersTests
{
    private const uint Creature = 24883, Stranger = 5, Bolt = 45008, Beam = 45009;
    private const string Laugh = "Ha!", Cry = "No!";

    private static ScriptedCastUse Cast(DbScriptTable table, long id, uint? caster) => new(Bolt, new SniffScriptUse(table, id), caster);

    private static AmbientRecord Record(params AmbientKey[] actions)
    {
        var record = new AmbientRecord { Entry = Creature };
        foreach (var action in actions)
            record.Actions[action] = new AmbientObservation();
        return record;
    }

    private static ScriptsOfOthers Saying(params (string Text, SniffScriptUse Script)[] lines)
    {
        var texts = new TextUsages();
        foreach (var (text, script) in lines)
        {
            texts.Add(text, 1);
            texts.Of(text)!.Scripts.Add(script);
        }
        return new ScriptsOfOthers([], texts);
    }

    private static CombatLine Line(string text) => new(CombatCast.Death, 100, 0, new SceneStep { Kind = SceneStepKind.Talk, Entry = Creature, Time = 0, Text = text });

    [TestCase(Creature, true)]
    [TestCase(Stranger, false)]
    [TestCase(null, false, Description = "the spell of the script never hit it")]
    public void ASpellOfAnotherScriptIsNotDrafted(uint? caster, bool isOfOther)
    {
        var record = Record(AmbientKey.Of(Bolt), AmbientKey.Of(Beam));
        new ScriptsOfOthers([Cast(DbScriptTable.Spell, 45013, caster)], new TextUsages()).TakeOut([record]);
        Assert.Multiple(() =>
        {
            Assert.That(record.Actions.ContainsKey(AmbientKey.Of(Bolt)), Is.EqualTo(!isOfOther));
            Assert.That(record.Actions.ContainsKey(AmbientKey.Of(Beam)), Is.True);
            Assert.That(record.DeedsOfOthers, Has.Count.EqualTo(isOfOther ? 1 : 0));
        });
    }

    [TestCase(DbScriptTable.CreatureDeath, Creature, true)]
    [TestCase(DbScriptTable.CreatureDeath, Stranger, false)]
    [TestCase(DbScriptTable.Event, 16326u, true)]
    [TestCase(DbScriptTable.Relay, 1u, false, Description = "its own script can start it")]
    public void ALineOfAnotherScriptIsNotDrafted(DbScriptTable table, uint id, bool isOfOther)
    {
        var notes = new List<string>();
        var left = Saying((Cry, new SniffScriptUse(table, id))).Without(Creature, [Line(Cry), Line(Laugh)], notes);
        Assert.That((left.Count, notes.Count), Is.EqualTo(isOfOther ? (1, 1) : (2, 0)));
    }

    [Test]
    public void ARandomChoiceStaysWhole()
    {
        var script = new SniffScriptUse(DbScriptTable.Event, 1);
        AmbientRecord Speaker()
        {
            var record = Record(AmbientKey.Lines);
            foreach (var text in new[] { Laugh, Cry })
                record.Actions[AmbientKey.Lines].Lines.Add(new SniffEvent { Type = SniffEventType.Chat, Text = text });
            return record;
        }
        var (partly, whole) = (Speaker(), Speaker());
        Saying((Cry, script)).TakeOut([partly]);
        Saying((Cry, script), (Laugh, script)).TakeOut([whole]);
        Assert.That((partly.Actions.Count, whole.Actions.Count), Is.EqualTo((1, 0)));
    }
}
