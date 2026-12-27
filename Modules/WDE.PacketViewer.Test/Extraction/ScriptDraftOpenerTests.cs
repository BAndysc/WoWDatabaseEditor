using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;

namespace WDE.PacketViewer.Test.Extraction;

public class ScriptDraftOpenerTests
{
    private static string Ids(JsonObject draft) => string.Join(" ", draft["script"]!["events"]!.AsArray().Select(e => (int)e!["id"]!));

    [Test]
    public void DraftGoesAfterTheExistingEvents()
    {
        var draft = JsonNode.Parse("""{"entryOrGuid": 1, "script": {"events": [{"id": 8}, {"id": 9}]}}""")!.AsObject();

        ScriptDraftOpener.AddTo(JsonNode.Parse("""[{"id": 1}, {"id": 2}]""")!.AsArray(), draft);

        Assert.That(Ids(draft), Is.EqualTo("1 2 8 9"));
        ScriptDraftOpener.AddTo(null, draft);
        Assert.That(Ids(draft), Is.EqualTo("1 2 8 9"));
    }
}
