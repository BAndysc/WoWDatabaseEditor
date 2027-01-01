using System.Linq;
using System.Text.Json.Nodes;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts.Models;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class DbScriptWaitsTests
{
    private static readonly DbScriptRow Talk = new() { Kind = DbScriptRowKind.Step, Command = DbScriptCommand.Talk };

    /// <summary>A number is a wait, null a line.</summary>
    private static JsonArray Script(params int?[] rows) => [.. rows.Select(ms => (JsonNode)DraftJson.ToJson(ms is { } wait ? DbScriptRow.Wait(wait) : Talk))];

    private static int?[] Read(JsonArray rows) => [.. rows.Select(row => (int?)DraftJson.Read<DbScriptRow>(row!.ToJsonString()).Milliseconds)];

    private static SeenRow Seen(int row, int planned, long seen) => new(row, new TimeRange(planned, planned), seen);

    [Test]
    public void WaitsBecomeLongerShorterOrNew()
    {
        // said at 0, 2 and 5 s, once right after the other. Seen at 0, 4, 4 and 6 s, and the last one waits for the first time
        var rows = Script(null, 2000, null, 1000, 2000, null, null);
        var changes = DbScriptWaits.Correct(rows, new SeenList("x", [Seen(0, 0, 0), Seen(2, 2000, 4000), Seen(5, 5000, 4000), Seen(6, 5000, 6000)], null));
        Assert.That(Read(rows), Is.EqualTo(new int?[] { null, 4000, null, null, 2000, null }));
        Assert.That(changes.Select(c => c.Row), Is.EqualTo(new[] { 2, 5, 6 }));
    }

    [Test]
    public void ACommentStaysWhereItIs()
    {
        var rows = Script(null, 2000, null);
        rows.Insert(2, DraftJson.ToJson(DbScriptRow.Comment("then")));
        DbScriptWaits.Correct(rows, new SeenList("x", [Seen(0, 0, 0), Seen(3, 2000, 5000)], null));
        Assert.That(Read(rows), Is.EqualTo(new int?[] { null, 5000, null, null }));
    }

    [Test]
    public void ConditionsAreLeftAlone()
    {
        var rows = Script(null, 2000, null);
        rows.Insert(0, DraftJson.ToJson(new DbScriptRow { Kind = DbScriptRowKind.If, ConditionId = 5 }));
        Assert.That(DbScriptWaits.Correct(rows, new SeenList("x", [Seen(1, 0, 0), Seen(3, 2000, 5000)], null)), Is.Empty);
    }
}
