using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class PlayPausesTests
{
    private const string Actor = "a";

    private static PlayPauses Of(long[] plays, params (long Time, string Guid)[] gone) => PlayPauses.Of(
        [.. plays.Select(time => new SceneBuilder.ScenePlay(Actor, (int)time, time, []))],
        [.. gone.Select(g => new SniffEvent { Type = SniffEventType.OutOfRange, TimeMs = g.Time, Guid = g.Guid })]);

    [Test]
    public void APauseOutOfSightDoesNotCount()
    {
        var pauses = Of([0, 430_000, 587_500], (100_000, Actor), (200_000, Actor));
        Assert.That(pauses, Is.EqualTo(new PlayPauses(new SceneRepeat(157_000, 158_000), 1, true)));
        Assert.That(pauses.Describe(), Does.StartWith("every 157 - 158 s (pauses left out"));
    }

    [Test]
    public void AnotherOneCanGo() => Assert.That(Of([0, 30_000], (10_000, "b")).Describe(), Is.EqualTo("every 30 - 30 s"));

    [Test]
    public void WithoutAPauseInSightAllCountWithADoubt()
    {
        var pauses = Of([0, 300_000], (10_000, Actor));
        Assert.That(pauses, Is.EqualTo(new PlayPauses(new SceneRepeat(300_000, 300_000), 1, false)));
        Assert.That(pauses.Describe(), Does.Contain("can be played more often"));
    }
}
