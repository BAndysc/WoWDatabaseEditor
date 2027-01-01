using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services.Mcp;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class MangosLinesTests
{
    private const uint Entry = 28113;

    private static IDatabaseProvider Database()
    {
        var database = Substitute.For<IDatabaseProvider>();
        database.GetBroadcastTextsByTextAsync(Arg.Any<string>()).Returns(call =>
        {
            var text = Substitute.For<IBroadcastText>();
            text.Id.Returns(uint.Parse(call.Arg<string>()));
            text.Text.Returns(call.Arg<string>());
            return Task.FromResult<IReadOnlyList<IBroadcastText>>([text]);
        });
        database.GetCreatureTextsByEntryAsync(Arg.Any<uint>()).Returns(Task.FromResult<IReadOnlyList<ICreatureText>>([]));
        return database;
    }

    private static SceneStep Line(int texts, long time = 0) => new() { Kind = SceneStepKind.Talk, Entry = Entry, Time = time, Text = "101", Others = [.. Enumerable.Range(102, texts - 1).Select(id => new SpokenLine(id.ToString()))] };

    private static MangosScriptDraftWriter Writer() => new(Database(), DispatchProxy.Create<IMySqlExecutor, MangosScriptDraftWriterTests.NoRows>(), Substitute.For<IMcpToolCaller>());

    [TestCase(3, EventAiActionType.Text, 0)]
    [TestCase(7, EventAiActionType.TextOfTemplate, 7, Description = "an action takes only three")]
    public async Task ManyLinesOfAnEventAreATemplate(int texts, EventAiActionType expected, int rows)
    {
        List<string> notes = [];
        var drafts = await Writer().Combat(Entry, [], [new CombatLine(CombatCast.Aggro, 100, 0, Line(texts))], notes);
        var action = drafts.Select(d => d.Arguments).OfType<EventAiDraft>().Single().Script.Events[0].Actions![0];
        var template = ScriptDrafts.Of(drafts).RowsOf<MangosRandomTemplateRow>(MangosRandomTemplateRow.Table).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(action.Id, Is.EqualTo(expected));
            Assert.That(template, Has.Count.EqualTo(rows));
            Assert.That(notes, Is.Empty);
        });
        if (rows > 0)
            Assert.That(action.Params.ToArray(), Is.EqualTo(new long[] { 0, (long)EventAiTarget.Invoker, template[0].Id }));
    }

    [Test]
    public async Task AStepWhichIsLeftOutLeavesOnePause()
    {
        List<string> notes = [];
        var drafts = await Writer().Scene(Entry, [Line(1), new SceneStep { Kind = SceneStepKind.Follow, Entry = Entry, Time = 2000 }, Line(1, 9000), new SceneStep { Kind = SceneStepKind.Follow, Entry = Entry, Time = 12000 }], null, null, notes);
        var rows = drafts.Select(d => d.Arguments).OfType<DbScriptDraft>().Single().Rows;
        Assert.That(rows.Select(r => r.Milliseconds ?? 0), Is.EqualTo(new[] { 0, 9000, 0 }));
        Assert.That(notes.Count(n => n.Contains("begins to follow")), Is.EqualTo(2));
    }

    [Test]
    public async Task TheSameLinesOfASceneAreOneTemplate()
    {
        var drafts = await Writer().Scene(Entry, [Line(6), Line(6, 5000), Line(4, 9000)], null, null, []);
        var template = ScriptDrafts.Of(drafts).RowsOf<MangosRandomTemplateRow>(MangosRandomTemplateRow.Table).ToList();
        var talks = drafts.Select(d => d.Arguments).OfType<DbScriptDraft>().SelectMany(d => d.Rows).Where(r => r.Command == DbScriptCommand.Talk).ToList();
        Assert.Multiple(() =>
        {
            Assert.That(template.Select(r => r.Target), Is.EqualTo(new[] { 101, 102, 103, 104, 105, 106 }));
            Assert.That(talks.Select(t => t[DbScriptParameters.RandomTemplate]), Is.EqualTo(new double[] { template[0].Id, template[0].Id, 0 }));
            Assert.That(talks[2][DbScriptParameters.RandomText(4)], Is.EqualTo(104));
        });
    }
}
