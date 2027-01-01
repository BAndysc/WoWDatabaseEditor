using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class ScenePlaysTests
{
    private static SniffEvent Emote(int packet, long time, int emote, string guid = "actor") =>
        new() { Packet = packet, TimeMs = time, Type = SniffEventType.Emote, Emote = emote, Guid = guid };

    private static IEnumerable<SniffEvent> Play(int packet, long time) => new[]
    {
        Emote(packet, time, 5), Emote(packet + 1, time + 1000, 1, "other"), Emote(packet + 2, time + 10000, 5), Emote(packet + 3, time + 12000, 6)
    };

    [Test]
    public void FindsAllPlays()
    {
        var events = Play(10, 1000).Concat(Play(20, 200500)).Concat(new[] { Emote(25, 250000, 5) }).Concat(Play(30, 400000)).ToList();
        var plays = SceneBuilder.FindPlays(SceneBuilder.SceneOf(events, "actor", 20, 23), events, "actor");
        Assert.That(plays.Select(p => (p.Packet, p.TimeMs)), Is.EqualTo(new[] { (10, 1000L), (20, 200500L), (30, 400000L) }));
    }

    [Test]
    public void SameStepsWithOtherPausesAreNotTheScene()
    {
        var events = Play(10, 1000).Concat(new[] { Emote(20, 100000, 5), Emote(21, 150000, 5), Emote(22, 160000, 6) }).ToList();
        Assert.That(SceneBuilder.FindPlays(SceneBuilder.SceneOf(events, "actor", 10, 13), events, "actor"), Has.Count.EqualTo(1));
    }

    [Test]
    public void WalksToOtherPlacesAreNotTheScene()
    {
        SniffEvent Walk(int packet, long time, float x) => new() { Packet = packet, TimeMs = time, Type = SniffEventType.Move, Guid = "actor", Position = [x, 0, 0] };
        List<SniffEvent> Events(float offset) =>
            [Walk(1, 0, 10), Walk(2, 5000, 20), Walk(3, 9000, 30), Walk(11, 60000, 10 + offset), Walk(12, 65000, 20 + offset), Walk(13, 69000, 30 + offset)];
        int Plays(List<SniffEvent> events) => SceneBuilder.FindPlays(SceneBuilder.SceneOf(events, "actor", 1, 3), events, "actor").Count;
        Assert.That(Plays(Events(1)), Is.EqualTo(2));
        Assert.That(Plays(Events(50)), Is.EqualTo(1));
    }

    /// <summary>It comes, and talks with somebody without words.</summary>
    private static IEnumerable<SniffEvent> Talk(int packet, long time, params int[] emotes) =>
        emotes.Select((emote, i) => Emote(packet + 1 + i, time + 10_000 * (i + 1), emote))
            .Prepend(new SniffEvent { Packet = packet, TimeMs = time, Type = SniffEventType.Move, Guid = "actor", Position = [10, 0, 0] });

    [TestCase(new[] { 6, 274, 1 }, true, Description = "the same ones in another order")]
    [TestCase(new[] { 1, 5, 6 }, false, Description = "always the same")]
    public void WhoTalksWithoutWordsPlaysRandomGestures(int[] others, bool isRandom)
    {
        List<SniffEvent> events = [.. Talk(10, 1000, 1, 5, 6), .. Talk(20, 101_000, others), .. Talk(30, 201_000, others)];
        var plays = SceneBuilder.FindPlays(SceneBuilder.SceneOf(events, "actor", 10, 13), events, "actor");
        Assert.That(plays, Has.Count.EqualTo(3));
        List<SceneStep> steps = [.. events.Take(4).Where(e => e.Emote != null).Select(e => new SceneStep { Kind = SceneStepKind.Emote, Entry = 7, Actor = "actor", Id = (uint)e.Emote!.Value, Time = e.TimeMs - 1000 })];
        Assert.That(SceneRandomGestures.Merge(steps, 1000, plays, events).Count(), Is.EqualTo(isRandom ? 1 : 0));
        Assert.That(steps[0].OtherEmotes, Is.EquivalentTo(isRandom ? new uint[] { 5, 6, 274 } : []));
    }

    [Test]
    public void LinesOfOtherPlaysReplaceTheirGesture()
    {
        static SniffEvent Chat(int packet, long time, string text, int? emote) => new() { Packet = packet, TimeMs = time, Type = SniffEventType.Chat, Text = text, Emote = emote, Entry = 7, Guid = "actor" };

        var scene = Play(10, 1000).Where(e => e.Guid == "actor").ToList();
        // the second gesture is 2 s late in the other plays
        var other = new List<SniffEvent>
        {
            Emote(50, 90000, 5), Chat(51, 102000, "Oy!", 5), Emote(53, 104000, 6), Chat(54, 105000, "%s grumbles", null), Chat(55, 300000, "Much later", null),
            Emote(60, 390000, 5), Chat(61, 402000, "Hey!", 5), Emote(63, 404000, 6)
        };
        foreach (var e in scene)
            e.Entry = 7;
        var steps = scene.Select(e => new SceneStep { Kind = SceneStepKind.Emote, Entry = 7, Id = (uint)e.Emote!.Value, Time = e.TimeMs - 1000 }).ToList();
        var plays = SceneBuilder.FindPlays(scene, other, "actor");
        Assert.That(plays, Has.Count.EqualTo(2));
        foreach (var play in plays)
            SceneBuilder.AddUnheardLines(steps, 1000, play, other, new HashSet<uint> { 7 }, 7);
        Assert.That(steps.Select(s => (s.Kind, s.Time, s.Text)), Is.EqualTo(new[]
        {
            (SceneStepKind.Emote, 0L, (string?)null), (SceneStepKind.Talk, 10000L, "Oy!"), (SceneStepKind.Emote, 12000L, null), (SceneStepKind.Talk, 13000L, "%s grumbles")
        }));
        Assert.That(steps[1].OtherTexts, Is.EqualTo(new[] { "Hey!" }));
    }

    /// <summary>It says one of two lines, and each has a gesture of its own.</summary>
    [TestCase(false, new[] { "Well.|I need more bandages." })]
    [TestCase(true, new[] { "Well.", "I need more bandages." }, Description = "in the other play it says both")]
    [TestCase(false, new[] { "Well.", "I need more bandages." }, 700, Description = "the pause is another one, so it is another line")]
    public void AnotherLineAtTheSameTimeIsAnAlternative(bool saysBoth, string[] expected, int later = 0)
    {
        SniffEvent Line(int packet, long time, string text, int emote) => new() { Packet = packet, TimeMs = time, Type = SniffEventType.Chat, Text = text, Emote = emote, Guid = "actor" };
        List<SniffEvent> events = [.. Play(10, 1000), Line(14, 20000, "Well.", 274), .. Play(20, 200000), Line(24, 219050 + later, "I need more bandages.", 1)];
        if (saysBoth)
            events.Add(Line(25, 219100, "Well.", 274));
        foreach (var e in events)
            e.Entry = 7;
        var scene = SceneBuilder.SceneOf(events, "actor", 10, 14);
        var steps = scene.Select(e => new SceneStep
        {
            Kind = e.Text == null ? SceneStepKind.Emote : SceneStepKind.Talk, Entry = 7, Actor = "actor", Id = (uint)e.Emote!.Value, Text = e.Text, Time = e.TimeMs - 1000
        }).ToList();

        foreach (var play in SceneBuilder.FindPlays(scene, events, "actor"))
            SceneBuilder.AddUnheardLines(steps, 1000, play, events, new HashSet<uint> { 7 }, 7);

        Assert.That(steps.Where(s => s.Kind == SceneStepKind.Talk).Select(s => string.Join("|", s.Texts)).Order(), Is.EquivalentTo(expected));
        Assert.That(steps.SelectMany(s => s.Lines).Single(l => l.Text == "I need more bandages.").Emote, Is.EqualTo(1));
    }

    /// <summary>In the other play the fight ended in another way.</summary>
    [TestCase(10, false)]
    [TestCase(60, true, Description = "the player was too far away in the scene")]
    public void ALineWhichThePlayerWouldHaveHeardIsNotAdded(float yards, bool isAdded)
    {
        List<SniffEvent> events = [new() { Packet = 1, TimeMs = 0, Type = SniffEventType.InRange, Guid = "actor", Position = [0, 0, 0] },
            .. Play(10, 1000), .. Play(20, 200000), new() { Packet = 24, TimeMs = 205000, Type = SniffEventType.Chat, Text = "You have won!", ChatType = 12, Guid = "actor" }];
        foreach (var e in events)
            e.Entry = 7;
        var scene = SceneBuilder.SceneOf(events, "actor", 10, 13);
        var steps = scene.Select(e => new SceneStep { Kind = SceneStepKind.Emote, Entry = 7, Actor = "actor", Id = (uint)e.Emote!.Value, Time = e.TimeMs - 1000 }).ToList();
        var player = new PlayerTrack();
        player.Add(0, new ScenePosition(yards, 0, 0));
        var places = new ActorPlaces(events, ["actor"], new Dictionary<string, SniffObjectInfo> { ["actor"] = new() { Guid = "actor", Entry = 7 } }, 1000) { Player = player, EndMs = 20000 };
        var notSaid = new List<SniffEvent>();

        var added = SceneBuilder.FindPlays(scene, events, "actor").SelectMany(p => SceneBuilder.AddUnheardLines(steps, 1000, p, events, new HashSet<uint> { 7 }, 7, places, notSaid)).ToList();

        Assert.That(added, Has.Count.EqualTo(isAdded ? 1 : 0));
        Assert.That(notSaid, Has.Count.EqualTo(isAdded ? 0 : 1));
    }

    [TestCase(204800, false, Description = "it greets a player who comes by, and goes on")]
    [TestCase(199800, true, Description = "that starts the play")]
    public void AnAnswerToThePlayerInAnotherPlayIsNotAdded(long hitAt, bool isAdded)
    {
        List<SniffEvent> events = [.. Play(10, 1000), .. Play(20, 200000), new() { Packet = 24, TimeMs = hitAt == 199800 ? 200010 : 205000, Type = SniffEventType.Chat, Text = "Hello!", Guid = "actor" }];
        foreach (var e in events)
            e.Entry = 7;
        events.Insert(events.FindIndex(e => e.TimeMs > hitAt), new() { Packet = 19, TimeMs = hitAt, Type = SniffEventType.SpellCast, Spell = 60909, Guid = "player", ObjectType = UniversalHighGuid.Player, Target = "actor" });
        var scene = SceneBuilder.SceneOf(events, "actor", 10, 13);
        var steps = scene.Select(e => new SceneStep { Kind = SceneStepKind.Emote, Entry = 7, Actor = "actor", Id = (uint)e.Emote!.Value, Time = e.TimeMs - 1000 }).ToList();

        var added = SceneBuilder.FindPlays(scene, events, "actor").SelectMany(p => SceneBuilder.AddUnheardLines(steps, 1000, p, events, new HashSet<uint> { 7 }, 7)).ToList();

        Assert.That(added, Has.Count.EqualTo(isAdded ? 1 : 0));
    }

    [Test]
    public void EachPlayKnowsItsQuest()
    {
        static SniffEvent Accept(int packet, long time, uint quest) => new() { Packet = packet, TimeMs = time, Type = SniffEventType.QuestAccept, Quest = quest, Guid = "actor" };
        List<SniffEvent> events = [Accept(9, 0, 100), .. Play(10, 1000), Accept(19, 199000, 200), .. Play(20, 200000), .. Play(30, 400000)];
        var scene = SceneBuilder.SceneOf(events, "actor", 10, 13);
        var plays = SceneBuilder.FindPlays(scene, events, "actor");
        Assert.That(plays.Select(p => p.Quest), Is.EqualTo(new uint?[] { 100, 200, null }));

        Assert.That(SceneBuilder.RemoveOtherQuests(plays, scene, events).Select(p => p.Quest), Is.EqualTo(new uint?[] { 200 }));
        Assert.That(plays, Has.Count.EqualTo(2), "nobody knows why the last one began");
    }

    [Test]
    public void LinesOfAnotherCreatureOfTheEntryAreNotOfTheScene()
    {
        var events = Play(10, 1000).Concat(Play(20, 200000)).ToList();
        events.Insert(5, new SniffEvent { Packet = 19, TimeMs = 200000, Type = SniffEventType.Chat, Text = "Oy!", Entry = 7, Guid = "neighbour" });
        foreach (var e in events)
            e.Entry = 7;
        var scene = SceneBuilder.SceneOf(events, "actor", 10, 13);
        var steps = scene.Select(e => new SceneStep { Kind = SceneStepKind.Emote, Entry = 7, Id = (uint)e.Emote!.Value, Time = e.TimeMs - 1000 }).ToList();
        foreach (var play in SceneBuilder.FindPlays(scene, events, "actor"))
            Assert.That(SceneBuilder.AddUnheardLines(steps, 1000, play, events, new HashSet<uint> { 7 }, 7), Is.Empty);
    }
}
