using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;

namespace WDE.PacketViewer.Test.Extraction;

public class PlayPausesTests
{
    private const string Actor = "a";

    private static PlayPauses Of(long[] plays, params (long Time, string Guid)[] gone) => PlayPauses.Of(Actor, plays,
        [.. gone.Select(g => new SniffEvent { Type = SniffEventType.OutOfRange, TimeMs = g.Time, Guid = g.Guid })]);

    [Test]
    public void APauseOutOfSightDoesNotCount()
    {
        var pauses = Of([0, 430_000, 587_500], (100_000, Actor), (200_000, Actor));
        Assert.That(pauses, Is.EqualTo(new PlayPauses(new SceneRepeat(157_000, 158_000), 1, true)));
        Assert.That(pauses.Describe(), Does.StartWith("every 157 - 158 s (pauses left out"));
    }

    private static SniffEvent Says(long time, string text) => new() { Type = SniffEventType.Chat, TimeMs = time, Guid = Actor, Text = text };

    [Test]
    public void AnotherTalkInBetweenIsOfTheSameTimer()
    {
        SniffEvent[] lines = [Says(0, "A"), Says(15_000, "B"), Says(205_000, "A"), Says(220_000, "B"), Says(384_000, "C"), Says(390_000, "D"), Says(534_000, "A")];
        var pauses = PlayPauses.Of(Actor, [0, 205_000, 534_000], lines);
        Assert.That((pauses.Repeat, pauses.OtherTalk?.Text), Is.EqualTo((new SceneRepeat(150_000, 205_000), "C")));
        Assert.That(pauses.Describe(), Does.Contain("one of its talks by chance"));
    }

    [Test]
    public void WithoutAPauseOfTheSceneAloneSomethingElseCanStartTheOtherTalk()
    {
        SniffEvent[] lines = [Says(0, "A"), Says(150_000, "C"), Says(300_000, "A")];
        Assert.That(PlayPauses.Of(Actor, [0, 300_000], lines), Is.EqualTo(new PlayPauses(new SceneRepeat(300_000, 300_000), 0, true)));
    }

    [Test]
    public void ALateLineOfTheSceneIsNoOtherTalk()
    {
        SniffEvent[] lines = [Says(0, "A"), Says(40_000, "B"), Says(200_000, "A"), Says(240_500, "B"), Says(400_000, "A")];
        Assert.That(PlayPauses.Of(Actor, [0, 200_000, 400_000], lines).OtherTalk, Is.Null);
    }

    [Test]
    public void WhatItSaysInAFightIsNoOtherTalk()
    {
        SniffEvent[] events = [Says(0, "A"), new() { Type = SniffEventType.CombatEnter, TimeMs = 99_900, Guid = Actor }, Says(100_000, "Die!"), Says(200_000, "A")];
        Assert.That(PlayPauses.Of(Actor, [0, 200_000], events).OtherTalk, Is.Null);
    }

    [Test]
    public void AnotherOneCanGo() => Assert.That(Of([0, 30_000], (10_000, "b")).Describe(), Is.EqualTo("every 30 - 30 s"));

    [Test]
    public void WithoutAPauseInSightAllCountWithADoubt()
    {
        var pauses = Of([0, 300_000], (10_000, Actor));
        Assert.That(pauses, Is.EqualTo(new PlayPauses(new SceneRepeat(300_000, 300_000), 1, false)));
        Assert.That(pauses.Describe(), Does.Contain("says nothing about how often"));
    }
}
