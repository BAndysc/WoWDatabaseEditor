using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class KillCreditsTests
{
    private const uint Crusader = 28090, Speaker = 28000, Stranger = 28050, CreditSpell = 100, OtherSpell = 101;
    private const long Start = 5000;

    private readonly List<string> notes = new();
    private readonly IDbcSpellService spells = Substitute.For<IDbcSpellService>();

    [SetUp]
    public void Setup()
    {
        notes.Clear();
        scripted = [];
        spells.Exists(CreditSpell).Returns(true);
        spells.GetSpellEffectsCount(CreditSpell).Returns(1);
        spells.GetSpellEffectType(CreditSpell, 0).Returns(SpellEffectType.KillCredit2);
        spells.GetSpellEffectMiscValueA(CreditSpell, 0).Returns(Crusader);
    }

    private static string ActorOf(uint entry) => $"guid of {entry}";

    private readonly Dictionary<string, SniffObjectInfo> objects = new[] { Speaker, Crusader, Stranger }.ToDictionary(ActorOf,
        entry => new SniffObjectInfo { Guid = ActorOf(entry), ObjectType = UniversalHighGuid.Creature, Entry = entry });

    private static SniffEvent SpellOfPlayer(long time, uint target) => new()
        { Type = SniffEventType.SpellCast, TimeMs = Start + time, Spell = OtherSpell, ObjectType = UniversalHighGuid.Player, Guid = "player", Target = ActorOf(target) };

    private static SceneStep Say(uint entry, long time) => new() { Kind = SceneStepKind.Talk, Entry = entry, Actor = ActorOf(entry), Time = time, Text = "We can win this war!" };

    private static SniffEvent Credit(long time, string? victim = null) =>
        new() { Type = SniffEventType.QuestKillCredit, Packet = 10, TimeMs = Start + time, Id = Crusader, Quest = 12509, Guid = victim, ObjectType = victim != null ? UniversalHighGuid.Creature : null };

    [TestCase(true, false)]
    [TestCase(false, true)]
    public async Task ACreatureWhichCountsAsTheOneOfTheCreditDied(bool hasCredit, bool isOfScript)
    {
        const uint stalker = 47401;
        SniffEvent[] events = [new() { Type = SniffEventType.Death, Packet = 9, TimeMs = Start + 2000, Guid = "stalker", Entry = stalker, ObjectType = UniversalHighGuid.Creature }, Credit(2000)];
        var database = Substitute.For<IDatabaseProvider>();
        database.GetCreatureTemplate(stalker).Returns(new AbstractCreatureTemplate { Entry = stalker, KillCredit1 = hasCredit ? Crusader : 0 });
        shared = await KillCredits.FindShared(events, 1, 20, database);
        Assert.That(Add(events).Exists(s => s.Kind == SceneStepKind.KillCredit), Is.EqualTo(isOfScript));
    }

    /// <summary>An escort: the credit comes when the wagon is there.</summary>
    [TestCase(47000, 47260, true)]
    [TestCase(47000, 49000, false, Description = "long after the arrival")]
    [TestCase(1000, 1260, false, Description = "a few steps")]
    public void WhoArrivesGivesTheCredit(int movesMs, int creditAt, bool isGiver)
    {
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Move, Entry = Speaker, Actor = ActorOf(Speaker), Time = 0, MovesMs = movesMs, Position = [1, 2, 3] }];
        // (more than a moment after the begin of the short one)
        KillCredits.Add(steps, Start - (movesMs < 5000 ? 1000 : 0), [ActorOf(Speaker)], objects, [Credit(creditAt)], 1, 20, spells, shared, new SpellScriptCredits(scripted, objects), notes);
        Assert.That(steps.Exists(s => s.Kind == SceneStepKind.KillCredit && s.Entry == Speaker), Is.EqualTo(isGiver));
        Assert.That(notes[0], isGiver ? Does.Contain("arrives at the end of its way") : Does.Contain("find out what gives it"));
    }

    /// <summary>The script of a creature ends when it despawns.</summary>
    [TestCase(true, Crusader)]
    [TestCase(false, Speaker)]
    public void WhoIsGoneGivesNoCredit(bool despawns, uint giver)
    {
        List<SceneStep> steps = [Say(Crusader, 0), new() { Kind = despawns ? SceneStepKind.Despawn : SceneStepKind.Emote, Entry = Speaker, Actor = ActorOf(Speaker), Time = 7000 }];
        KillCredits.Add(steps, Start, [ActorOf(Speaker), ActorOf(Crusader)], objects, [Credit(8450)], 1, 20, spells, shared, new SpellScriptCredits(scripted, objects), notes);
        Assert.That(steps.Single(s => s.Kind == SceneStepKind.KillCredit).Entry, Is.EqualTo(giver));
    }

    private IReadOnlySet<KillCredits.SharedKill> shared = new HashSet<KillCredits.SharedKill>();

    private IReadOnlyList<ScriptedSpellCredit> scripted = [];

    /// <summary>The player opens the cage, and the script of that spell waits before it gives the credit.</summary>
    [TestCase(0u, Crusader, 4000, true)]
    [TestCase(Crusader, Stranger, 4000, true, Description = "the script names the creature")]
    [TestCase(0u, Speaker, 4000, false, Description = "another one is hit")]
    [TestCase(Stranger, Crusader, 4000, false, Description = "a credit for somebody else")]
    [TestCase(0u, Crusader, 0, false, Description = "too long after it")]
    public void TheScriptOfASpellGivesItLater(uint creature, uint hit, int delay, bool isGiven)
    {
        scripted = [new ScriptedSpellCredit(OtherSpell, creature, delay)];
        SniffEvent[] events = [SpellOfPlayer(0, hit), Credit(9000)];
        Assert.That(Add(events).Exists(s => s.Kind == SceneStepKind.KillCredit), Is.EqualTo(!isGiven));
        Assert.That(notes.Single().Contains("from the script of the spell"), Is.EqualTo(isGiven));
        Assert.That(KillCredits.Find(events, Start, 1, 20, spells, new SpellScriptCredits(scripted, objects)).Single().Spell, Is.EqualTo(isGiven ? OtherSpell : (uint?)null));
    }

    private List<SceneStep> Add(params SniffEvent[] events)
    {
        List<SceneStep> steps = [Say(Speaker, 0), Say(Crusader, 2000), Say(Speaker, 2500), Say(Speaker, 9000)];
        KillCredits.Add(steps, Start, [ActorOf(Speaker), ActorOf(Crusader)], objects, events, 1, 20, spells, shared, new SpellScriptCredits(scripted, objects), notes);
        return steps;
    }

    /// <summary>The player freed it and gets on a horse in the same second.</summary>
    [TestCase(150, true, 0)]
    [TestCase(150, false, 1, Description = "it speaks to nobody")]
    [TestCase(900, true, 1, Description = "too late to be the answer")]
    public void TheCreatureOfTheCreditThanksThePlayer(int after, bool isToPlayer, int count)
    {
        List<SceneStep> steps = [Say(Speaker, 0), Say(Speaker, 2500)];
        var thanks = new SniffEvent { Type = SniffEventType.Chat, Packet = 11, TimeMs = Start + 2600 + after, Guid = ActorOf(Crusader), Entry = Crusader, ObjectType = UniversalHighGuid.Creature,
            Text = "You have my thanks, stranger.", Target = isToPlayer ? "player" : null };
        KillCredits.Add(steps, Start, [ActorOf(Speaker)], objects, [SpellOfPlayer(2500, Speaker), Credit(2600), thanks], 1, 20, spells, shared, new SpellScriptCredits(scripted, objects), notes);
        Assert.That(steps.Count(s => s.Kind == SceneStepKind.KillCredit), Is.EqualTo(count));
        Assert.That(notes.Single().Contains("speaks to the player right after it"), Is.EqualTo(count == 0));
    }

    [TestCase(Crusader, true)]
    [TestCase(Speaker, false)]
    public void ACreditOfATalkIsExplained(uint talksTo, bool isExplained)
    {
        Add(new SniffEvent { Type = SniffEventType.GossipHello, Packet = 8, TimeMs = Start + 5000, Entry = talksTo, Guid = ActorOf(talksTo) }, Credit(5130));
        Assert.That(notes.Single().Contains("gossip hello"), Is.EqualTo(isExplained));
    }

    [Test]
    public void TheActorOfTheCreditGivesIt()
    {
        var steps = Add(Credit(2600));
        Assert.That(steps.Select(s => (s.Kind, s.Entry, s.Time)).ElementAt(3), Is.EqualTo((SceneStepKind.KillCredit, Crusader, 2600L)));
        Assert.That(notes.Single(), Does.Contain($"with the script of {Crusader}"));
    }

    [TestCase(100, true)]
    [TestCase(5000, false)]
    public void AnAreatriggerCanGiveIt(int before, bool isTold)
    {
        Add(new SniffEvent { Type = SniffEventType.PlayerEnterAreatrigger, Id = 6021, TimeMs = Start + 2600 - before }, Credit(2600));
        Assert.That(notes.Single().Contains("areatrigger 6021"), Is.EqualTo(isTold));
    }

    [TestCase(-20, 1, Description = "the scene begins with it")]
    [TestCase(-1000, 0, Description = "of what was before the scene")]
    public void ACreditRightBeforeTheFirstPacket(long time, int count)
    {
        var credit = Credit(time);
        credit.Packet = 0;
        Assert.That(Add(credit).Count(s => s.Kind == SceneStepKind.KillCredit), Is.EqualTo(count));
    }

    [Test]
    public void ACreditForATalkToAnActorComesBeforeItsFirstLine()
    {
        var credit = new SniffEvent { Type = SniffEventType.QuestKillCredit, Packet = 0, TimeMs = Start - 190, Id = Speaker, Quest = 24768 };
        var option = new SniffEvent { Type = SniffEventType.GossipSelect, TimeMs = Start - 250, Entry = Speaker, Guid = ActorOf(Speaker) };
        Assert.That(Add(option, credit)[0], Has.Property(nameof(SceneStep.Kind)).EqualTo(SceneStepKind.KillCredit).And.Property(nameof(SceneStep.Entry)).EqualTo(Speaker));
    }

    [Test]
    public void TheSameMomentHasOneTime() => Assert.That(Add(Credit(9050)).Last(), Has.Property(nameof(SceneStep.Time)).EqualTo(9000L).And.Property(nameof(SceneStep.Entry)).EqualTo(Speaker));

    [Test]
    public void ACreditWithACauseIsNotOfTheScript()
    {
        const string victim = "victim";
        Assert.That(Add(Credit(2000, victim), new SniffEvent { Type = SniffEventType.Death, TimeMs = Start + 1900, Guid = victim }), Has.Count.EqualTo(4));
        Assert.That(Add(Credit(2000), new SniffEvent { Type = SniffEventType.Death, TimeMs = Start + 1900, Guid = victim, Entry = Crusader, ObjectType = UniversalHighGuid.Creature }), Has.Count.EqualTo(4));
        Assert.That(Add(Credit(2000), new SniffEvent { Type = SniffEventType.SpellCast, TimeMs = Start + 1900, Spell = CreditSpell }), Has.Count.EqualTo(4));
        Assert.That(notes, Is.Empty);
        Assert.That(Add(Credit(2000), new SniffEvent { Type = SniffEventType.SpellCast, TimeMs = Start + 1900, Spell = OtherSpell }), Has.Count.EqualTo(5));
    }

    /// <summary>A shot of a cannon hits two of an entry, and the player gets two credits.</summary>
    [Test]
    public void EachOneWhichIsHitGivesOneCredit()
    {
        SniffEvent shot = new() { Type = SniffEventType.SpellCast, Packet = 9, TimeMs = Start + 2000, Spell = OtherSpell, ObjectType = UniversalHighGuid.Vehicle, Guid = "cannon", ByPlayer = true, Targets = ["other", ActorOf(Speaker)] };
        objects["other"] = new SniffObjectInfo { Guid = "other", ObjectType = UniversalHighGuid.Creature, Entry = Speaker };
        Assert.That(Add(shot, Credit(2000), Credit(2000)).Where(s => s.Kind == SceneStepKind.KillCredit).Select(s => s.Entry), Is.EqualTo(new[] { Speaker }));
        Assert.That(notes, Has.Count.EqualTo(1));
    }

    [TestCase(Speaker, true)]
    [TestCase(Stranger, false, Description = "it is of another script")]
    public void WhoIsHitByThePlayerGivesIt(uint hit, bool isInScene)
    {
        var credits = Add(SpellOfPlayer(2500, hit), Credit(2600)).Where(s => s.Kind == SceneStepKind.KillCredit).Select(s => s.Entry);
        Assert.That(credits, Is.EqualTo(isInScene ? new[] { hit } : []));
        Assert.That(notes.Single(), Does.Contain($"player hit {hit}").Or.Contain($"script of {hit}"));
    }

    [Test]
    public void ACreditRightBeforeTheAnswerIsOfTheScene()
    {
        var credit = Credit(-100);
        credit.Packet = 0;
        Assert.That(Add(SpellOfPlayer(-150, Speaker), credit)[0], Has.Property(nameof(SceneStep.Kind)).EqualTo(SceneStepKind.KillCredit).Or.Property(nameof(SceneStep.Time)).EqualTo(0L));
        Assert.That(notes, Has.Count.EqualTo(1));
        notes.Clear();
        credit.TimeMs -= 100;
        Assert.That(Add(credit), Has.Count.EqualTo(4), "nobody was hit, and it is no longer the same moment");
    }

    [Test]
    public void WithoutAnActorItIsOnlyANote()
    {
        Assert.That(Add(Credit(6000)), Has.Count.EqualTo(4));
        Assert.That(notes.Single(), Does.Contain("no actor does something"));
    }
}
