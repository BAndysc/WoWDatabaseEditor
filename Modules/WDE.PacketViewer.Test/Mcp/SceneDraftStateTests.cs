using System.Text.Json;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Mcp;

public class SceneDraftStateTests
{
    [TestCase("a script plays it", "who starts it?", "\"do_not_apply\"")]
    [TestCase(null, "who starts it?", "\"answer_questions\"")]
    [TestCase(null, null, "\"ready_for_review\"")]
    public void TheReaderLearnsWhatToDoNext(string? doNotApply, string? question, string expected) =>
        Assert.That(JsonSerializer.Serialize(SceneDraftStates.Of(doNotApply, [], question == null ? [] : [question])), Is.EqualTo(expected));
}
