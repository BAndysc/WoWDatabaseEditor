using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction;
using WDE.PacketViewer.Extraction.Extractors;
using WDE.PacketViewer.Extraction.Stories;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Extraction.Movement;
using WDE.PacketViewer.Processing.Processors.ActionReaction;
using WDE.QueryGenerators.Base;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

[FixtureLifeCycle(LifeCycle.InstancePerTestCase)]
public class StoryBuilderTests
{
    private const uint Quest = 7, OtherQuest = 8, Giver = 100, Wagon = 200, Driver = 300, Wolf = 400;

    private sealed class Names : IStoryDatabase
    {
        public string Quest(uint quest) => $"quest{quest}";
        public string Object(uint entry, bool isGameObject) => $"npc{entry}";
        public string Spell(uint spell) => $"spell{spell}";
        public string Item(uint item) => $"item{item}";
        public string Kind(string kind) => kind;
        public bool IsScripted(LineOfCreature line) => line.Text.StartsWith(Known);
    }

    /// <summary>How a line begins which a script of the database says.</summary>
    private const string Known = "Known";

    private readonly List<SniffEvent> events = [];
    private readonly Dictionary<int, RelatedScene> scenes = [];
    private readonly List<SniffObjectInfo> objects = [];

    private static string Guid(uint entry) => $"0x{entry}";

    private int Add(long time, SniffEventType type, uint entry = 0, uint? quest = null, string? text = null)
    {
        events.Add(new SniffEvent { Packet = events.Count + 1, TimeMs = time, Type = type, Quest = quest, Entry = entry == 0 ? null : entry, Guid = entry == 0 ? null : Guid(entry), ObjectType = UniversalHighGuid.Creature, Text = text });
        if (entry != 0 && !objects.Exists(o => o.Entry == entry))
            objects.Add(new SniffObjectInfo { Guid = Guid(entry), Entry = entry, ObjectType = UniversalHighGuid.Creature });
        return events.Count;
    }

    private void Scene(int trigger, int to, params uint[] actors) =>
        scenes[trigger] = new RelatedScene { FromPacket = trigger, ToPacket = to, Actors = [.. actors.Select(Guid)], Packets = [] };

    private static SniffCandidate Suggest(string kind, uint? entry, uint? quest = null, bool ofSpawn = false) => new()
    {
        Id = $"{kind}:{entry}:{quest}", Kind = kind, Title = kind, Confidence = ExtractionConfidence.High, Entry = entry, Quest = quest, DatabaseGuid = ofSpawn ? 1u : null
    };

    private List<SniffStory> Build(params SniffCandidate[] candidates) => Sort(candidates).Stories;

    private StoriesOfSniffs Sort(params SniffCandidate[] candidates) =>
        new StoryBuilder(new Names()).Build(events, objects, e => scenes.GetValueOrDefault(e.Packet), candidates);

    private static string Describe(SniffStory story) =>
        $"{story.Kind} {story.Name}: " + string.Join("; ", story.Chapters.Select(c => $"{c.Title} [{string.Join(", ", c.Parts.Select(p => $"{p.Candidate.Kind} {p.Candidate.Entry}"))}]"));

    [Test]
    public void AQuestHasWhatComesOfItsStepsInTheirOrder()
    {
        Scene(Add(1000, SniffEventType.QuestAccept, Giver, Quest), 1, Giver);
        var click = Add(5000, SniffEventType.PlayerSpellClick, Wagon);
        Scene(click, Add(6000, SniffEventType.Chat, Driver, text: "Hold on"), Wagon, Driver);
        Scene(Add(90000, SniffEventType.QuestReward, Giver, Quest), 4, Giver);

        var story = Build(Suggest("questtext", null, Quest), Suggest("combat", Wolf), Suggest("vehicle", Wagon), Suggest("coverage", Driver), Suggest("gossip", Giver));

        Assert.That(story.Select(Describe), Is.EqualTo(new[]
        {
            $"Quest quest7: The quest itself [questtext ]; Accepting it from npc{Giver} [gossip {Giver}]; Click on npc{Wagon} [scene , vehicle {Wagon}]",
            $"Creature npc{Wolf}: npc{Wolf} [combat {Wolf}]"
        }));
        Assert.That(story[0].Chapters[2].Facts, Does.Contain("1 line, the first one: \"Hold on\""));
    }

    [Test]
    public void AQuestWithScriptsForEverythingIsToldApart()
    {
        Scene(Add(1000, SniffEventType.QuestAccept, Giver, Quest), Add(6000, SniffEventType.Chat, Driver, text: $"{Known} line"), Giver, Driver);

        var sorted = Sort();

        Assert.That(sorted.Stories, Is.Empty);
        Assert.That(sorted.Known.Single().Chapters.Single(), Has.Property(nameof(StoryChapter.Seen)).Property(nameof(SniffSceneRange.Actors)).EqualTo(new[] { Guid(Giver), Guid(Driver) }));
    }

    [Test]
    public void HowSomebodyLooksFromAfarIsNotOfTheQuest()
    {
        Scene(Add(1000, SniffEventType.QuestAccept, Giver, Quest), 1, Giver);
        SniffCandidate Of(string kind, bool looks) => new() { Id = kind, Kind = kind, Title = kind, Confidence = ExtractionConfidence.High, Entry = Giver, IsOnlyOfLooks = looks };
        Assert.That(Build(Of("visibility", true), Of("template", false)).Select(Describe), Is.EqualTo(new[]
        {
            $"Quest quest7: Accepting it from npc{Giver} [template {Giver}]", $"Creature npc{Giver}: npc{Giver} [visibility {Giver}]"
        }));
    }

    [Test]
    public void TheOtherMissingSpawnsOfAnActorAreCounted()
    {
        Scene(Add(5000, SniffEventType.QuestAccept, Giver, Quest), Add(6000, SniffEventType.Chat, Driver, text: "Hold on"), Giver, Driver);
        SniffCandidate SpawnOf(ulong low) => new() { Id = $"spawn:{low}", Kind = "spawn", Title = "spawn", Confidence = ExtractionConfidence.High, Entry = Driver, DatabaseGuid = 1, SniffGuids = [low == 0 ? Guid(Driver) : $"other {low}"] };

        var facts = Build(SpawnOf(0), SpawnOf(1), SpawnOf(2))[0].Chapters.SelectMany(c => c.Facts);
        Assert.That(facts, Does.Contain($"2 more spawns of npc{Driver} are missing in the database, see the suggestions of the creature"));
    }

    [TestCase(Driver, true)]
    [TestCase(Giver, false, Description = "the giver goes on with the talk")]
    public void TheAnswerToAnAcceptEndsWithTheNextDeed(uint speaker, bool isCut)
    {
        var accept = Add(1000, SniffEventType.QuestAccept, Giver, Quest);
        Add(1100, SniffEventType.Chat, Giver, text: "Take the wagon.");
        var click = Add(60_000, SniffEventType.PlayerSpellClick, Wagon);
        var last = Add(60_200, SniffEventType.Chat, speaker, text: "Hold on");
        Scene(accept, last, Giver, Driver);
        Scene(click, last, Wagon, Driver);

        var whole = Build().SelectMany(s => s.Chapters).SelectMany(c => c.Parts).Single(p => p.Candidate.Id == $"story:{Quest}:Accept:{accept}").Candidate;
        Assert.That(whole.Scene!.ToPacket, Is.EqualTo(isCut ? click - 1 : last));
    }

    [TestCase(1000, false, Description = "it was over long before")]
    [TestCase(9_950, true, Description = "the server sends the answer first")]
    public void ATalkBeforeTheAcceptIsNoAnswer(int lineMs, bool isAnswer)
    {
        var line = Add(lineMs, SniffEventType.Chat, Driver, text: "Sign here.");
        var accept = Add(10_000, SniffEventType.QuestAccept, Giver, Quest);
        scenes[accept] = new RelatedScene { FromPacket = line, ToPacket = accept, Actors = [Guid(Giver), Guid(Driver)], Packets = [] };
        var talk = new SniffCandidate { Id = "talk", Kind = "scene", Title = "talk", Confidence = ExtractionConfidence.High, Entry = Driver, Scene = new SniffSceneRange(0, line, line, [Guid(Driver)]) };

        var quest = Build(talk, Suggest("gossip", Giver)).Where(s => s.Kind == StoryKind.Quest).SelectMany(s => s.Chapters).SelectMany(c => c.Parts);
        Assert.That(quest.Any(p => p.Candidate == talk), Is.EqualTo(isAnswer));
        var facts = Build(talk, Suggest("gossip", Giver)).Where(s => s.Kind == StoryKind.Quest).SelectMany(s => s.Chapters).SelectMany(c => c.Facts);
        Assert.That(facts.Single(), Does.StartWith(isAnswer ? "1 line" : "Before it: 1 line"));
    }

    [Test]
    public void WhereASpawnWandersIsNotOfTheQuest()
    {
        Scene(Add(1000, SniffEventType.QuestAccept, Giver, Quest), 1, Giver);
        var wander = new SniffCandidate { Id = "wander:1", Kind = "wander", Title = "wander", Confidence = ExtractionConfidence.High, Entry = Giver, DatabaseGuid = 1, SniffGuids = { Guid(Giver) } };
        Assert.That(Build(wander, Suggest("gossip", Giver)).Select(Describe), Is.EqualTo(new[]
        {
            $"Quest quest7: Accepting it from npc{Giver} [gossip {Giver}]",
            $"Creature npc{Giver}: npc{Giver} [wander {Giver}]"
        }));
    }

    [TestCase("It is done.", true)]
    [TestCase("Go now.", false, Description = "another answer")]
    public void AWholeSceneEndsBeforeItIsPlayedAgain(string answer, bool isAgain)
    {
        var reward = Add(1000, SniffEventType.QuestReward, Giver, Quest);
        Add(1100, SniffEventType.Chat, Giver, text: "It is done.");
        Add(9000, SniffEventType.Chat, Driver, text: "At last.");
        var asked = Add(60_000, SniffEventType.GossipSelect, Giver, text: "Did I miss it?");
        Scene(reward, Add(60_200, SniffEventType.Chat, Giver, text: answer), Giver, Driver);

        var whole = Build().SelectMany(s => s.Chapters).SelectMany(c => c.Parts).Single(p => p.Candidate.Id.StartsWith("story:")).Candidate;
        Assert.That(whole.Scene!.ToPacket, Is.EqualTo(isAgain ? asked - 1 : asked + 1));
        Assert.That(whole.Notes, Has.Exactly(isAgain ? 2 : 1).Items);
    }

    /// <summary>The trolls 34830 of quest 14069 stand in the area.</summary>
    [Test]
    public void AClickGetsTheCreditAndNotTheAreaBeforeIt()
    {
        var enter = Add(1000, SniffEventType.PlayerEnterAreatrigger);
        events[^1].Id = 5839;
        var click = Add(9000, SniffEventType.PlayerSpellClick, Wolf);
        Add(9100, SniffEventType.QuestKillCredit, quest: Quest);
        var line = Add(9200, SniffEventType.Chat, Wolf, text: "Ouch! Dat hurt!");
        Scene(enter, line, Wolf);
        Scene(click, line, Wolf);

        Assert.That(Build(Suggest("combat", Wolf)).SelectMany(s => s.Chapters).Select(c => c.Title), Has.None.Contains("5839").And.Some.EqualTo($"Click on npc{Wolf}"));
    }

    /// <summary>Butcherbots 39696 for the dead of quest 25111: each corpse summons its own one.</summary>
    [Test]
    public void TheNextTargetOfAnItemIsAnotherPlay()
    {
        const uint deploy = 74175, summon = 74176, nextWolf = Wolf + 1000, nextBot = Driver + 1000;
        Add(500, SniffEventType.CombatEnter, Wolf);
        Add(900, SniffEventType.Death, Wolf);
        var use = Use(2000, Wolf);
        Add(2200, SniffEventType.SpellCast, Wolf);
        events[^1].Spell = summon;
        Add(2200, SniffEventType.Spawn, Driver);
        Add(6000, SniffEventType.Chat, Driver, text: "Hooray for meat!");
        Use(7000, nextWolf);
        Add(7200, SniffEventType.Spawn, nextBot);
        var leaves = Add(9000, SniffEventType.Despawn, Driver);
        Scene(use, Add(12_000, SniffEventType.Chat, nextBot, text: "Chop!"), Driver, nextBot, nextWolf);
        Add(12_000, SniffEventType.QuestKillCredit, quest: Quest);

        var whole = Build().SelectMany(s => s.Chapters).SelectMany(c => c.Parts).First(p => p.Candidate.Id == $"story:{Quest}:Action:{use}").Candidate;
        Assert.That(whole.SniffGuids, Is.EquivalentTo(new[] { Guid(Wolf), Guid(Driver) }), "the corpse answers, though it was in a fight");
        Assert.That(whole.Scene!.ToPacket, Is.EqualTo(leaves));

        int Use(long time, uint target)
        {
            var used = Add(time, SniffEventType.PlayerUseItem);
            events[^1].Spell = deploy;
            events.Add(new SniffEvent { Packet = used + 1, TimeMs = time + 150, Type = SniffEventType.SpellCast, Spell = deploy, Guid = "player", ObjectType = UniversalHighGuid.Player, Target = Guid(target) });
            return used;
        }
    }

    [TestCase(0, false, true)]
    [TestCase(3, false, false, Description = "it trains everybody")]
    [TestCase(3, true, true, Description = "the credit tells that it is of the quest")]
    public void WhoTrainsOrSellsIsNotOfTheOnlyQuest(int icon, bool hasCredit, bool isOfQuest)
    {
        Add(1000, SniffEventType.QuestAccept, Giver, Quest);
        var asked = Add(60_000, SniffEventType.GossipSelect, Driver, text: "Teach me.");
        events[asked - 1].IsOfService = new GossipWindowOption(0, icon, "Teach me.").IsService;
        Scene(asked, Add(60_200, SniffEventType.Chat, Driver, text: "Come here."), Driver);
        if (hasCredit)
            Add(60_300, SniffEventType.QuestKillCredit, quest: Quest);

        var facts = Build().Where(s => s.Kind == StoryKind.Quest).SelectMany(s => s.Chapters).SelectMany(c => c.Facts);
        Assert.That(facts.Any(f => f.Contains("Come here.")), Is.EqualTo(isOfQuest));
    }

    [TestCase(10_000, 2, false, Description = "it says that all the time")]
    [TestCase(10_000, 1, true, Description = "perhaps another player accepted the quest")]
    [TestCase(1_500, 2, true, Description = "an answer comes that soon")]
    public void SmallTalkOfSomebodyNearIsNoAnswer(int afterMs, int otherTimes, bool isScene)
    {
        const string line = "There seems to be no end to them.";
        for (int i = 0; i < otherTimes; ++i)
            Add(i * 180_000, SniffEventType.Chat, Driver, text: line);
        var accept = Add(1_000_000, SniffEventType.QuestAccept, Giver, Quest);
        Scene(accept, Add(1_000_000 + afterMs, SniffEventType.Chat, Driver, text: line), Giver, Driver);

        var parts = Build().SelectMany(s => s.Chapters).SelectMany(c => c.Parts);
        Assert.That(parts.Any(p => p.Candidate.Id == $"story:{Quest}:Accept:{accept}"), Is.EqualTo(isScene));
    }

    /// <summary>Everybody who is near is an actor of both, but the line comes after the second step.</summary>
    [Test]
    public void ALineAfterTheNextStepIsOfThatOne()
    {
        var (first, second) = (Add(5000, SniffEventType.PlayerSpellClick, Wagon), Add(50000, SniffEventType.PlayerSpellClick, Wolf));
        var line = Add(60000, SniffEventType.Chat, Driver, text: "Hold on");
        Add(61000, SniffEventType.QuestKillCredit, quest: Quest);
        Scene(first, line, Wagon, Driver);
        Scene(second, line, Wolf, Driver);

        var chapters = Build(Suggest("vehicle", Wagon), Suggest("vehicle", Wolf)).Single(s => s.Kind == StoryKind.Quest).Chapters;
        Assert.That(chapters.Select(c => c.Facts.Any(f => f.Contains("Hold on"))), Is.EqualTo(new[] { false, true }));
    }

    [TestCase(3, true)]
    [TestCase(1, false, Description = "it can be there by chance")]
    public void WhatIsSeenOnlySinceTheCreditIsOfTheQuest(int count, bool isOfQuest)
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        var click = Add(5000, SniffEventType.PlayerSpellClick, Wagon);
        Add(6000, SniffEventType.QuestKillCredit, quest: Quest);
        Scene(click, 3, Wagon);
        for (int i = 0; i < count; ++i)
            Add(6500, SniffEventType.InRange, Wolf);

        Assert.That(Build(Suggest("vehicle", Wagon), Suggest("ambient", Wolf)).Any(s => s.Kind == StoryKind.Creature), Is.EqualTo(!isOfQuest));
    }

    /// <summary>Who came long before the quest was turned in belongs to what the player did before.</summary>
    [Test]
    public void ASceneBeforeTheTurnInIsOfTheActionWhichBeganIt()
    {
        var click = Add(5000, SniffEventType.PlayerSpellClick, Wagon);
        Add(6000, SniffEventType.Chat, Driver, text: "Hold on");
        var comes = Add(20000, SniffEventType.Spawn, Giver);
        Add(30000, SniffEventType.Chat, Giver, text: "You called me?");
        var ends = Add(50000, SniffEventType.Chat, Driver, text: "Farewell");
        Scene(click, ends, Wagon, Driver);
        var turnIn = Add(60000, SniffEventType.QuestReward, Giver, Quest);
        scenes[turnIn] = new RelatedScene { FromPacket = comes, ToPacket = turnIn, Actors = [Guid(Giver)], Packets = [] };

        var story = Build(Suggest("gossip", Giver)).Single();

        Assert.That(story.Chapters.Single(c => c.Parts.Any(p => p.Candidate.Kind == "gossip")).Title, Is.EqualTo($"Click on npc{Wagon}"));
        Assert.That(story.Chapters[0].Facts, Does.Contain("3 lines, the first one: \"Hold on\""));
    }

    [Test]
    public void WithTwoQuestsTheOneWhichGetsCreditHasTheAction()
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Add(0, SniffEventType.QuestAccept, Giver, OtherQuest);
        Scene(Add(5000, SniffEventType.PlayerSpellClick, Wagon), 3, Wagon);
        Add(6000, SniffEventType.QuestKillCredit, quest: OtherQuest);

        Assert.That(Describe(Build(Suggest("vehicle", Wagon)).Single()), Is.EqualTo($"Quest quest8: Click on npc{Wagon} [vehicle {Wagon}]"));
    }

    /// <summary>What the player shoots at from there dies, and nobody answers the click itself.</summary>
    [TestCase(50_000, true)]
    [TestCase(70_000, false, Description = "the player was off it")]
    public void WhatTheQuestGetsDuringARideIsOfTheClick(int credit, bool isOfQuest)
    {
        const uint shot = 64711;
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Add(0, SniffEventType.QuestAccept, Giver, OtherQuest);
        Add(5000, SniffEventType.PlayerSpellClick, Wagon);
        events.Add(new SniffEvent { Packet = 4, TimeMs = 5100, Type = SniffEventType.VehicleEnter, Guid = "player", ObjectType = UniversalHighGuid.Player, Target = Guid(Wagon) });
        Add(credit < 60_000 ? 49_900 : 50_000, SniffEventType.SpellCast, Wagon);
        events[^1].Spell = shot;
        void Credit()
        {
            Add(credit, SniffEventType.Death, Wolf);
            Add(credit, SniffEventType.QuestKillCredit, quest: OtherQuest);
        }
        if (credit < 60_000)
            Credit();
        events.Add(new SniffEvent { Packet = events.Count + 1, TimeMs = 60_000, Type = SniffEventType.VehicleExit, Guid = "player", ObjectType = UniversalHighGuid.Player });
        if (credit > 60_000)
            Credit();

        var target = new SniffCandidate { Id = "t", Kind = "spelltarget", Title = "t", Confidence = ExtractionConfidence.High, Details = new SpellTargetExtractor.SeenTargets(shot, 1, 1, [], [], []) };
        var stories = Build(Suggest("vehicle", Wagon), target);
        if (!isOfQuest)
            Assert.That(stories.Select(s => s.Kind), Has.None.EqualTo(StoryKind.Quest));
        else
        {
            Assert.That(Describe(stories.Single()), Is.EqualTo($"Quest quest8: Click on npc{Wagon} [vehicle {Wagon}, spelltarget ]"));
            Assert.That(stories.Single().Chapters.Single().Facts, Has.Some.EqualTo($"The player sits on npc{Wagon} for 54.9 s, which casts spell64711. The quest gets credit then (once)"));
        }
    }

    [TestCase("player", true)]
    [TestCase("stranger", false, Description = "somebody else gets on at that time")]
    public void AClickCanSummonWhatThePlayerSitsOn(string rider, bool isRide)
    {
        var click = new SniffEvent { Packet = 1, TimeMs = 0, Type = SniffEventType.PlayerSpellClick, Guid = "npc" };
        SniffEvent[] seen =
        [
            click, new() { Packet = 2, TimeMs = 1200, Type = SniffEventType.VehicleEnter, Guid = rider, ObjectType = UniversalHighGuid.Player, Target = "vehicle" },
            new() { Packet = 3, TimeMs = 9000, Type = SniffEventType.OutOfRange, Guid = "vehicle", ObjectType = UniversalHighGuid.Creature }, new() { Packet = 4, TimeMs = 9500, Type = SniffEventType.QuestKillCredit, Quest = Quest }
        ];
        var ride = PlayerRide.Of(seen, click, "player");
        Assert.That(ride?.Vehicle, Is.EqualTo(isRide ? "vehicle" : null));
        Assert.That((ride?.ToMs, ride?.Credits.Count ?? 0), Is.EqualTo(((long?)null, 0)), "nothing tells when the player got off, but it was before");
        Assert.That(PlayerRide.Of(seen, click, null), Is.Null, "nobody knows who the player is");
    }

    [Test]
    public void TheCreditOfAKillElsewhereIsNotForTheAction()
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Add(0, SniffEventType.QuestAccept, Giver, OtherQuest);
        Scene(Add(5000, SniffEventType.PlayerSpellClick, Wagon), 3, Wagon);
        Add(6000, SniffEventType.Death, Wolf);
        Add(6000, SniffEventType.QuestKillCredit, quest: OtherQuest);

        Assert.That(Build(Suggest("vehicle", Wagon)).Single().Kind, Is.EqualTo(StoryKind.Creature));
    }

    [Test]
    public void AQuestIsCompleteWithTheLastItemItWants()
    {
        const uint item = 45043;
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Add(0, SniffEventType.QuestAccept, Giver, OtherQuest);
        Scene(Add(5000, SniffEventType.PlayerUseItem), 6, Wolf);
        Add(7000, SniffEventType.PlayerSpellClick, Wagon);
        Scene(4, 6, Wagon);
        Add(7600, SniffEventType.ItemReceived);
        events[^1].Id = item;
        Add(7600, SniffEventType.QuestObjectivesComplete, quest: Quest);

        var quest = Build(Suggest("spellclick", Wagon), Suggest("vehicle", Wolf)).Single(s => s.Kind == StoryKind.Quest);
        Assert.That(Describe(quest), Is.EqualTo($"Quest quest7: Click on npc{Wagon} [spellclick {Wagon}]"));
        Assert.That(quest.Chapters.Single().Facts, Has.Some.EqualTo($"It gives the player item{item}"));
    }

    [Test]
    public void AnObjectWithTheCreditNeedsNoScriptButItsSpellATarget()
    {
        const uint banner = 202133, spell = 71857;
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Add(5000, SniffEventType.QuestKillCredit, banner, Quest);
        events[^1].ObjectType = UniversalHighGuid.GameObject;
        var search = new SniffCandidate
        {
            Id = "spelltarget", Kind = "spelltarget", Title = "", Confidence = ExtractionConfidence.High, Entry = spell,
            Details = new SpellTargetExtractor.SeenTargets(spell, 10, 1, [], [new SpellTargetExtractor.SeenTarget(SpellTargetKind.GameObject, banner, 10)], [])
        };
        var quest = Build(search).Single();
        Assert.That(Describe(quest), Is.EqualTo($"Quest quest7: Objective: npc{banner} [spelltarget {spell}]"));
        Assert.That(quest.Chapters.Single().Facts.Single(), Does.Contain("no script is needed"));
    }

    [TestCase(1000, true)]
    [TestCase(60_000, false, Description = "it was there already when the creature died")]
    public void ABossWhichLeavesTheItemIsOfTheQuest(long appearsAfter, bool isLeft)
    {
        const uint egg = 500, item = 50261;
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Add(5000, SniffEventType.Death, Wolf);
        events[^1].Position = [10, 10, 0];
        var appears = Add(5000 + appearsAfter, SniffEventType.Spawn, egg);
        objects[^1] = new SniffObjectInfo { Guid = Guid(egg), Entry = egg, ObjectType = UniversalHighGuid.GameObject, FirstPacket = appears, FirstPosition = [11, 10, 0] };
        Add(70_000, SniffEventType.Loot, egg);
        events[^1].ObjectType = UniversalHighGuid.GameObject;
        Add(71_000, SniffEventType.ItemReceived);
        events[^1].Id = item;
        Add(71_000, SniffEventType.QuestObjectivesComplete, quest: Quest);
        var waits = Suggest("scene", Driver);
        waits = new SniffCandidate { Id = waits.Id, Kind = waits.Kind, Title = waits.Title, Confidence = waits.Confidence, Entry = Driver, Scene = new SniffSceneRange(0, 2, 2, [Guid(Driver)]) { StartedByDeathOf = Wolf } };

        var stories = Build(Suggest("combat", Wolf), waits);
        if (!isLeft)
        {
            Assert.That(stories.Select(s => s.Kind), Has.None.EqualTo(StoryKind.Quest));
            return;
        }
        var quest = stories.Single(s => s.Kind == StoryKind.Quest);
        Assert.That(Describe(quest), Is.EqualTo($"Quest quest7: Collecting item{item} from npc{egg} [combat {Wolf}, scene {Driver}]"));
        Assert.That(quest.Chapters.Single().Facts, Is.EqualTo(new[] { $"npc{egg} appears where npc{Wolf} dies" }));
    }

    [Test]
    public void WithTwoQuestsAndNoCreditItIsOfNone()
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Add(0, SniffEventType.QuestAccept, Giver, OtherQuest);
        Scene(Add(5000, SniffEventType.PlayerSpellClick, Wagon), 3, Wagon);

        Assert.That(Build(Suggest("vehicle", Wagon)).Single().Kind, Is.EqualTo(StoryKind.Creature));
    }

    [Test]
    public void TheCreditOfAScriptHasNoVictim()
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Add(5000, SniffEventType.QuestKillCredit, quest: Quest);
        events[^1].Id = Wolf;

        Assert.That(Describe(Build(Suggest("scene", Wolf)).Single()), Is.EqualTo($"Quest quest7: Objective: npc{Wolf} [scene {Wolf}]"));
    }

    /// <summary>The credit names an invisible creature, and the one with the script does something then.</summary>
    [TestCase(5000, true)]
    [TestCase(9000, false, Description = "something else")]
    public void WhoGivesTheCreditIsOfTheQuest(long begins, bool isOfQuest)
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Add(5000, SniffEventType.QuestKillCredit, quest: Quest);
        events[^1].Id = Wolf;
        var cast = Add(begins, SniffEventType.SpellCast, Driver);

        var stories = Build(SceneOf(Driver, cast, cast), Suggest("coverage", Driver));
        Assert.That(stories.Exists(s => s.Quest == Quest), Is.EqualTo(isOfQuest));
        if (isOfQuest)
            Assert.That(Describe(stories.Single()), Is.EqualTo($"Quest quest7: Objective: npc{Wolf} [scene {Driver}, coverage {Driver}]"));
    }

    [Test]
    public void OtherSpawnsOfWhoIsWantedAreNotOfTheQuest()
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Add(5000, SniffEventType.QuestKillCredit, Wolf, Quest);

        Assert.That(Build(Suggest("combat", Wolf), Suggest("wander", Wolf, ofSpawn: true)).Select(Describe), Is.EqualTo(new[]
        {
            $"Quest quest7: Objective: npc{Wolf} [combat {Wolf}]", $"Creature npc{Wolf}: npc{Wolf} [wander {Wolf}]"
        }));
    }

    [Test]
    public void TheSameActionSeveralTimesIsOneChapter()
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        for (int i = 1; i <= 3; ++i)
            Scene(Add(i * 30000, SniffEventType.PlayerSpellClick, Wagon), i + 1, Wagon);
        // (nobody answers)
        Add(120_000, SniffEventType.PlayerSpellClick, Wagon);

        Assert.That(Build(Suggest("vehicle", Wagon)).Single().Chapters.Single().Title, Is.EqualTo($"Click on npc{Wagon}, 4 times"));
    }

    [TestCase(1000, null, Description = "it was over long before")]
    [TestCase(18_000, "Before it: 1 line")]
    [TestCase(21_000, "1 line")]
    public void OnlyALineRightBeforeAnActionIsTold(int lineMs, string? told)
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        int click, line = 0;
        if (lineMs < 20_000)
            line = Add(lineMs, SniffEventType.Chat, Driver, text: "Hold on");
        click = Add(20_000, SniffEventType.PlayerSpellClick, Wagon);
        if (line == 0)
            line = Add(lineMs, SniffEventType.Chat, Driver, text: "Hold on");
        scenes[click] = new RelatedScene { FromPacket = Math.Min(line, click), ToPacket = Math.Max(line, click), Actors = [Guid(Wagon), Guid(Driver)], Packets = [] };

        var facts = Build(Suggest("vehicle", Wagon)).SelectMany(s => s.Chapters).SelectMany(c => c.Facts).Where(f => f.Contains("line"));
        Assert.That(facts.Select(f => f.Split(',')[0]), Is.EqualTo(told == null ? [] : new[] { told }));
    }

    [Test]
    public void TheWaysOfSeveralCreaturesAreNoSum()
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        var click = Add(1000, SniffEventType.PlayerSpellClick, Wagon);
        foreach (var (guid, ms) in new[] { ("a", 6000u), ("a", 7000u), ("b", 8000u) })
        {
            events.Add(new SniffEvent { Packet = events.Count + 1, TimeMs = 1000, Type = SniffEventType.Move, Entry = Wolf, Guid = guid, ObjectType = UniversalHighGuid.Creature, DurationMs = ms });
            if (!objects.Exists(o => o.Guid == guid))
                objects.Add(new SniffObjectInfo { Guid = guid, Entry = Wolf, ObjectType = UniversalHighGuid.Creature });
        }
        scenes[click] = new RelatedScene { FromPacket = click, ToPacket = events.Count, Actors = [Guid(Wagon), "a", "b"], Packets = [] };
        Assert.That(Build(Suggest("vehicle", Wagon)).SelectMany(s => s.Chapters).SelectMany(c => c.Facts), Does.Contain($"npc{Wolf} ×2 are on their way, the longest one for 13 s"));
    }

    /// <summary>The player gave up the first time.</summary>
    [Test]
    public void TheTimeWithTheCreditStandsForTheOthers()
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        var first = Add(5000, SniffEventType.PlayerSpellClick, Wagon);
        Scene(first, Add(6000, SniffEventType.Chat, Driver, text: "Hold on"), Wagon, Driver);
        var second = Add(50000, SniffEventType.PlayerSpellClick, Wagon);
        var line = Add(51000, SniffEventType.Chat, Wolf, text: "Howl");
        Scene(second, line, Wagon, Wolf);
        Add(51500, SniffEventType.QuestKillCredit, quest: Quest);

        var chapter = Build(Suggest("vehicle", Wagon)).Single(s => s.Kind == StoryKind.Quest).Chapters.Last();
        Assert.That(chapter.Parts.Single(p => p.Candidate.Kind == "scene").Candidate.Id, Does.EndWith($":{second}"));
        Assert.That(chapter.Facts, Has.Some.Contains("Howl").And.None.Contains("Hold on"));
    }

    /// <summary>The credit comes later, but the scene begins with the first click.</summary>
    [Test]
    public void AClickInTheMiddleOfTheSceneChangesNothing()
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        var first = Add(5000, SniffEventType.PlayerSpellClick, Wagon);
        var greeting = Add(6000, SniffEventType.Chat, Driver, text: "Hold on");
        var second = Add(8000, SniffEventType.PlayerSpellClick, Wagon);
        var line = Add(9000, SniffEventType.Chat, Driver, text: "Go");
        foreach (var click in new[] { first, second })
            scenes[click] = new RelatedScene { FromPacket = first, ToPacket = line, Actors = [Guid(Wagon), Guid(Driver)], Packets = [first, greeting, second, line] };
        Add(9500, SniffEventType.QuestKillCredit, quest: Quest);

        var chapter = Build(Suggest("vehicle", Wagon)).Single(s => s.Kind == StoryKind.Quest).Chapters.Last();
        Assert.That(chapter.Facts, Has.Some.Contains("Hold on"));
    }

    [TestCase(400, true)]
    [TestCase(5000, false)]
    public void AnAreaTriggerWhichGivesTheCreditIsAStep(long creditAfter, bool isStep)
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Add(5000, SniffEventType.PlayerEnterAreatrigger);
        events[^1].Id = 5174;
        Add(5000 + creditAfter, SniffEventType.QuestKillCredit, Wolf, Quest);

        Assert.That(Build(Suggest("vehicle", Wolf)).SelectMany(s => s.Chapters).Any(c => c.Title.Contains("5174") && c.Facts[0].Contains($"npc{Wolf}")), Is.EqualTo(isStep));
    }

    [Test]
    public void ASceneIsOfTheLastThingBeforeItBegins()
    {
        var turnIn = Add(0, SniffEventType.QuestReward, Giver, Quest);
        var accept = Add(1000, SniffEventType.QuestAccept, Giver, OtherQuest);
        var line = Add(2000, SniffEventType.Chat, Driver, text: "Let's go");
        var click = Add(3000, SniffEventType.QuestAccept, Wagon, Quest + 2);
        foreach (var packet in new[] { turnIn, accept, click })
            scenes[packet] = new RelatedScene { FromPacket = Math.Min(packet, line), ToPacket = click, Actors = [Guid(Driver)], Packets = [] };

        Assert.That(Build(Suggest("coverage", Driver)).Select(Describe), Is.EqualTo(new[] { $"Quest quest8: Accepting it from npc{Giver} [scene ]" }));
    }

    [Test]
    public void WhoIsSummonedTellsMoreThanALineBefore()
    {
        var turnIn = Add(0, SniffEventType.QuestReward, Giver, Quest);
        Add(1000, SniffEventType.Chat, Giver, text: "Are you there?");
        var accept = Add(8000, SniffEventType.QuestAccept, Giver, OtherQuest);
        var spawn = Add(8300, SniffEventType.Spawn, Driver);
        foreach (var packet in new[] { turnIn, accept })
            scenes[packet] = new RelatedScene { FromPacket = turnIn, ToPacket = spawn, Actors = [Guid(Driver), Guid(Giver)], Packets = [] };

        Assert.That(Build(Suggest("coverage", Driver)).Select(Describe), Is.EqualTo(new[] { $"Quest quest8: Accepting it from npc{Giver} [coverage {Driver}]" }));
    }

    /// <summary>A sure part, which has a start of its own, is easier to script.</summary>
    [TestCase(ExtractionConfidence.Medium, "scene", "vehicle")]
    [TestCase(ExtractionConfidence.High, "scene", "scene", "vehicle")]
    public void AllWhoPlayTogetherAreOneSceneInsteadOfItsParts(ExtractionConfidence confidence, params string[] kinds)
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        var click = Add(5000, SniffEventType.PlayerSpellClick, Wagon);
        Add(6000, SniffEventType.Chat, Driver, text: "Hold on");
        Scene(click, Add(9000, SniffEventType.Chat, Wolf, text: "Grr"), Driver, Wolf, Wagon);
        var part = new SniffCandidate { Id = "scene", Kind = "scene", Title = "", Confidence = confidence, Scene = new SniffSceneRange(0, 3, 3, [Guid(Driver)]) };

        var parts = Build(part, Suggest("coverage", Driver), Suggest("vehicle", Wagon)).Single().Chapters.Single().Parts;
        Assert.That(parts.Select(p => p.Candidate.Kind), Is.EqualTo(kinds));
        Assert.That(parts[0].Candidate.Scene!.Actors, Is.EqualTo(new[] { Guid(Driver), Guid(Wolf) }), "who only is there has nothing to do");
        Assert.That(parts[0].Candidate.Summary, Is.EqualTo(new[] { $"0:01  npc{Driver}: Hold on", $"0:04  npc{Wolf}: Grr" }));
    }

    /// <summary>The first time failed: its actors are in the scene, too, but only go away.</summary>
    [TestCase(0, 1)]
    [TestCase(6000, 0, Description = "a battle")]
    public void ActorsOfTheFirstTryAreNoneOfTheSecond(int othersActAfterMs, int scenesOfAll)
    {
        const int others = 25;
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        for (uint i = 0; i < others; ++i)
            Add(1000, SniffEventType.Emote, 1000 + i);
        var use = Add(5000, SniffEventType.PlayerUseItem);
        Add(6000, SniffEventType.Chat, Driver, text: "He's coming.");
        for (uint i = 0; i < others; ++i)
            Add(6000 + othersActAfterMs, othersActAfterMs == 0 ? SniffEventType.Despawn : SniffEventType.Emote, 1000 + i);
        Scene(use, Add(13_000, SniffEventType.Chat, Wolf, text: "Grr"), [Driver, Wolf, .. Enumerable.Range(1000, others).Select(i => (uint)i)]);
        var parts = Build(Suggest("coverage", Driver)).Single(s => s.Kind == StoryKind.Quest).Chapters.Single().Parts;
        Assert.That(parts.Count(p => p.Candidate.Id.StartsWith("story:")), Is.EqualTo(scenesOfAll));
    }

    private static SniffCandidate SceneOf(uint entry, int from, int to, long? startedAt = null, uint? spell = null) => new()
    {
        Id = $"scene:{entry}", Kind = "scene", Title = "", Confidence = ExtractionConfidence.High, Entry = entry,
        Scene = new SniffSceneRange(0, from, to, [Guid(entry)]) { StartedAtMs = startedAt, StartedBySpell = spell }
    };

    [Test]
    public void AScenePlayedLaterBelongsToTheSpellWhichStartsIt()
    {
        const uint awaken = 19938;
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        var use = Add(5000, SniffEventType.PlayerUseItem);
        events[^1].Spell = awaken;
        Scene(use, Add(6000, SniffEventType.Chat, Driver, text: "Back to work!"), Driver);
        var later = Add(90_000, SniffEventType.Chat, Driver, text: "Back to work!");

        var chapter = Build(SceneOf(Driver, later, later, spell: awaken)).Single().Chapters.Single();
        Assert.That(chapter.At!.Value.Packet, Is.EqualTo(use));
        Assert.That(chapter.Parts.Select(p => p.Candidate.Id), Is.EqualTo(new[] { $"scene:{Driver}" }), "there is no other scene of the first use");
    }

    /// <summary>The client tells the use of a ball and chain as an item first, and the object casts another spell on the slave.</summary>
    [Test]
    public void AnObjectWithTheSpellOfThePlayerIsUsedOnce()
    {
        const uint ofObject = 70354;
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Add(0, SniffEventType.QuestAccept, Giver, OtherQuest);
        Scene(Add(5000, SniffEventType.PlayerUseItem), 4, Driver);
        var use = Add(5000, SniffEventType.PlayerUseGameobject, Wagon);
        Add(5000, SniffEventType.SpellCast, Wagon);
        (events[^1].Spell, events[^1].Targets) = (ofObject, [Guid(Driver)]);
        Add(5000, SniffEventType.QuestKillCredit, quest: Quest);
        Scene(use, Add(6000, SniffEventType.Chat, Driver, text: "Thank you..."), Driver);
        var later = Add(90_000, SniffEventType.Chat, Driver, text: "Thank you...");

        var chapter = Build(SceneOf(Driver, later, later, spell: ofObject)).Single(s => s.Kind == StoryKind.Quest).Chapters.Single();
        Assert.That(chapter.At!.Value.Packet, Is.EqualTo(use));
        Assert.That(chapter.Parts.Select(p => p.Candidate.Id), Is.EqualTo(new[] { $"scene:{Driver}" }));
    }

    [Test]
    public void ASceneBelongsToWhatStartsItNotToWhatWasRightBefore()
    {
        var turnIn = Add(0, SniffEventType.QuestReward, Giver, Quest);
        var kneels = Add(200, SniffEventType.StandState, Giver);
        var accept = Add(3000, SniffEventType.QuestAccept, Giver, OtherQuest);
        var line = Add(3300, SniffEventType.Chat, Giver, text: "Go swiftly");
        Scene(turnIn, accept, Giver);
        Scene(accept, line, Giver);
        Assert.That(QuestOf(SceneOf(Giver, kneels, line, startedAt: 3000)), Is.EqualTo(OtherQuest));
        Assert.That(QuestOf(SceneOf(Giver, kneels, line)), Is.EqualTo(Quest), "nobody knows better");

        uint? QuestOf(SniffCandidate scene) => Build(scene).Single(s => s.Chapters.Any(c => c.Parts.Any(p => p.Candidate == scene))).Quest;
    }

    [Test]
    public void LinesInAnUnknownLanguageHaveNoText()
    {
        var accept = Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Add(100, SniffEventType.Chat, Giver);
        events[^1].UnclearText = "Anu ri dieb ";
        Scene(accept, Add(200, SniffEventType.Chat, Giver, text: "Known one"), Giver);
        Assert.That(Build(Suggest("coverage", Giver)).Single().Chapters.Single().Facts,
            Is.EqualTo(new[] { "1 line, the first one: \"Known one\"", "1 line in a language which the player does not understand, e.g. \"Anu ri dieb\"" }));
    }

    [Test]
    public void ASuggestionOfAQuestIsNotTakenByAnotherOne()
    {
        var accept = Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Scene(accept, Add(200, SniffEventType.Emote, Giver), Giver);
        Assert.That(Build(Suggest("oldquest", Giver, OtherQuest)).Select(s => s.Quest), Is.EqualTo(new uint?[] { OtherQuest }));
    }

    [Test]
    public void AFightIsNoPartOfTheScene()
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        var click = Add(5000, SniffEventType.PlayerSpellClick, Wagon);
        var line = Add(6000, SniffEventType.Chat, Driver, text: "Hold on");
        Add(8000, SniffEventType.Emote, Wolf);
        Add(20000, SniffEventType.CombatEnter, Wolf);
        Add(20000, SniffEventType.CombatEnter, Driver);
        Add(20500, SniffEventType.Chat, Wolf, text: "Grr");
        Scene(click, Add(40000, SniffEventType.Chat, Driver, text: "I need a potion"), Driver, Wolf, Wagon);

        var scene = Build().Single().Chapters.Single().Parts.Single().Candidate;
        Assert.That(scene.Scene!.Actors, Is.EqualTo(new[] { Guid(Driver) }));
        Assert.That(scene.Scene.ToPacket, Is.EqualTo(line));
        Assert.That(scene.Summary, Is.EqualTo(new[] { $"0:01  npc{Driver}: Hold on" }));
    }

    [Test]
    public void WhoIsClickedAfterItGaveUpIsPartOfTheScene()
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        Add(2000, SniffEventType.CombatEnter, Wolf);
        var click = Add(5000, SniffEventType.PlayerSpellClick, Wolf);
        Add(6000, SniffEventType.Chat, Wolf, text: "Gotcha!");
        Scene(click, Add(9000, SniffEventType.Chat, Driver, text: "Over here"), Wolf, Driver);
        Assert.That(Build().Single().Chapters.Single().Parts.Single().Candidate.Scene!.Actors, Is.EquivalentTo(new[] { Guid(Wolf), Guid(Driver) }));
    }

    [TestCase(true)]
    [TestCase(false)]
    public void WhoDoesNothingIsNoActor(bool isSpokenTo)
    {
        Add(-1000, SniffEventType.InRange, Wolf);
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        var click = Add(5000, SniffEventType.PlayerSpellClick, Wagon);
        Add(6000, SniffEventType.Chat, Driver, text: "Hold on");
        if (isSpokenTo)
            events[^1].Target = Guid(Wolf);
        Scene(click, Add(9000, SniffEventType.Chat, Driver, text: "Here we are"), Driver, Wolf);
        Assert.That(Build().Single().Chapters.Single().Parts.Single().Candidate.Scene!.Actors, Is.EquivalentTo(isSpokenTo ? new[] { Guid(Driver), Guid(Wolf) } : new[] { Guid(Driver) }));
    }

    /// <summary>The driver of the first wagon goes away when the player asks for another one.</summary>
    [TestCase(true, 2)]
    [TestCase(false, 3, Description = "nobody comes instead")]
    public void WhoIsReplacedIsOfTheFirstTry(bool comesAnother, int actors)
    {
        const uint first = 77;
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        var click = Add(5000, SniffEventType.PlayerSpellClick, Wagon);
        Add(5000, SniffEventType.Emote, first);
        Add(5100, SniffEventType.Despawn, first);
        if (comesAnother)
            Add(5100, SniffEventType.Spawn, Driver);
        Add(6000, SniffEventType.Chat, Driver, text: "Hold on");
        Scene(click, Add(9000, SniffEventType.Chat, Wolf, text: "Here we are"), first, Driver, Wolf);
        objects[objects.FindIndex(o => o.Entry == first)] = new SniffObjectInfo { Guid = Guid(first), Entry = Driver, ObjectType = UniversalHighGuid.Creature };
        Assert.That(Build().Single().Chapters.Single().Parts.Single().Candidate.Scene!.Actors, Has.Count.EqualTo(actors));
    }

    /// <summary>The player goes on into the cave while the guide still walks: who waits there is of the cave.</summary>
    [Test]
    public void WhoBeginsWithTheNextThingIsNoPartOfTheScene()
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        var click = Add(5000, SniffEventType.PlayerSpellClick, Wagon);
        Add(6000, SniffEventType.Chat, Driver, text: "Follow me");
        var enter = Add(20000, SniffEventType.PlayerEnterAreatrigger);
        Add(20100, SniffEventType.Chat, Wolf, text: "Who is there?");
        var arrives = Add(25000, SniffEventType.Chat, Driver, text: "Here we are");
        var ends = Add(30000, SniffEventType.Chat, Wolf, text: "Get out");
        Scene(click, ends, Driver, Wolf);
        Scene(enter, ends, Wolf);

        var whole = Build().Single().Chapters.SelectMany(c => c.Parts).Select(p => p.Candidate.Scene!).ToList();

        Assert.That(whole.Select(s => (s.FromPacket, s.ToPacket, string.Join(",", s.Actors))), Is.EqualTo(new[] { (click, arrives, Guid(Driver)), (enter, ends, Guid(Wolf)) }));
    }

    [TestCase("New line", 1)]
    [TestCase(Known + " line", 0, Description = "the database plays it")]
    public void ASceneWithNothingNewIsNotSuggested(string line, int stories)
    {
        Add(0, SniffEventType.QuestAccept, Giver, Quest);
        var click = Add(5000, SniffEventType.PlayerSpellClick, Wagon);
        Scene(click, Add(6000, SniffEventType.Chat, Driver, text: line), Driver);
        Assert.That(Build(), Has.Count.EqualTo(stories));
    }

    /// <summary>Some clients don't tell the end of a ride, but the player is back on the ship.</summary>
    [TestCase(true, 9000)]
    [TestCase(false, null, Description = "it can have been left long before")]
    public void WhoIsBackOnTheShipHasLeftTheVehicle(bool losesSeat, long? end)
    {
        const string rider = "player";
        const uint seat = 84362;
        SniffEvent click = new() { Packet = 1, TimeMs = 1000, Type = SniffEventType.PlayerSpellClick };
        SniffEvent[] events = [click, new() { Packet = 2, TimeMs = 1200, Type = SniffEventType.AuraApplied, Guid = rider, Spell = seat },
            new() { Packet = 3, TimeMs = 1200, Type = SniffEventType.VehicleEnter, Guid = rider, ObjectType = UniversalHighGuid.Player, Target = "gryphon" },
            new() { Packet = 4, TimeMs = 9000, Type = SniffEventType.VehicleEnter, Guid = rider, ObjectType = UniversalHighGuid.Player, Target = "ship" },
            new() { Packet = 5, TimeMs = 9000, Type = SniffEventType.AuraRemoved, Guid = rider, Spell = losesSeat ? seat : 1 }];
        Assert.That(PlayerRide.Of(events, click, rider)!.ToMs, Is.EqualTo(end));
    }
}
