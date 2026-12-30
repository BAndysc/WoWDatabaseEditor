using System.Collections.Generic;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.PacketViewer.Extraction;

namespace WDE.PacketViewer.Test.Extraction;

public class EmptyScriptsTests
{
    private const uint Entry = 28717, Spawn = 500;

    [TestCase("SmartAI", "", 1, true)]
    [TestCase("SmartAI", "", (int)Entry, false, Description = "it has a script")]
    [TestCase("SmartAI", "", -(int)Spawn, false, Description = "a spawn has one")]
    [TestCase("SmartAI", "boss_drakuru", 1, false, Description = "the server has one")]
    [TestCase("", "", 1, false, Description = "nobody says that it has one")]
    [TestCase("SmartAI", "", null, false, Description = "the database tells no scripts at all")]
    public async Task OnlyTheAiWithoutRowsIsEmpty(string aiName, string scriptName, int? scripted, bool isEmpty)
    {
        var creature = Substitute.For<ICreatureTemplate>();
        creature.Entry.Returns(Entry);
        creature.AIName.Returns(aiName);
        creature.ScriptName.Returns(scriptName);
        var spawn = Substitute.For<ICreature>();
        spawn.Guid.Returns(Spawn);
        var database = Substitute.For<IDatabaseProvider>();
        database.GetSmartScriptEntriesByType(SmartScriptType.Creature).Returns(scripted is { } id ? new List<int> { id } : []);
        database.GetCreaturesByEntryAsync(Entry).Returns(new List<ICreature> { spawn });
        Assert.That(await (await EmptyScripts.Load(database)).Has(creature), Is.EqualTo(isEmpty));
    }
}
