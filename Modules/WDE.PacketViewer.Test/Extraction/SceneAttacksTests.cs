using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SceneAttacksTests
{
    private const string Npc = "npc", Player = "player", Beast = "beast", Twin = "twin";
    private const uint Entry = 7;
    /// <summary>In the sniff, the line is said then.</summary>
    private const int Start = 1000;
    private const int LinePacket = 10, LastPacket = 20;

    private static readonly Dictionary<string, SniffObjectInfo> Objects = new()
    {
        [Npc] = new() { Guid = Npc, Entry = Entry, ObjectType = UniversalHighGuid.Creature },
        [Twin] = new() { Guid = Twin, Entry = Entry, ObjectType = UniversalHighGuid.Creature },
        [Beast] = new() { Guid = Beast, Entry = 8, ObjectType = UniversalHighGuid.Creature },
        [Player] = new() { Guid = Player, ObjectType = UniversalHighGuid.Player }
    };

    private List<SniffEvent> events = null!;
    private MeleeLog melee = null!;
    private List<SceneStep> steps = null!;

    [SetUp]
    public void Clear()
    {
        (events, melee) = ([], new MeleeLog());
        steps = [new SceneStep { Kind = SceneStepKind.Talk, Entry = Entry, Actor = Npc, Time = 0, Packet = LinePacket, Text = "Die!" }];
        Happens(0, SniffEventType.Chat);
    }

    /// <summary>The time is the one in the scene.</summary>
    private void Happens(int time, SniffEventType type, string who = Npc, string? target = null) => events.Add(new SniffEvent
    {
        Guid = who, Entry = Objects[who].Entry is > 0 and var entry ? entry : null, ObjectType = Objects[who].ObjectType, TimeMs = Start + time, Packet = LinePacket + events.Count, Type = type, Target = target,
        Spell = type == SniffEventType.SpellCast ? 100u : null
    });

    private SceneStep? Attack()
    {
        new SceneAttacks(events, melee, Objects).Add(steps, [Npc, Beast], Start, LastPacket);
        return steps.SingleOrDefault(s => s.Kind == SceneStepKind.Attack);
    }

    [Test]
    public void ItRunsToThePlayerAndFights()
    {
        Happens(2000, SniffEventType.Move, target: Player);
        steps.Add(new SceneStep { Kind = SceneStepKind.Move, Entry = Entry, Actor = Npc, Time = 2000, TargetsPlayer = true, Position = [1, 2, 3] });
        Happens(14000, SniffEventType.CombatEnter);

        Assert.That(Attack(), Is.Not.Null.And.Property(nameof(SceneStep.Time)).EqualTo(2000).And.Property(nameof(SceneStep.TargetsPlayer)).True);
        Assert.That(steps.Select(s => s.Kind), Is.EqualTo(new[] { SceneStepKind.Talk, SceneStepKind.Attack }), "the server moves it");
    }

    /// <summary>The spell alone does not begin a fight when others of the entry do something else after it.</summary>
    [TestCase(true)]
    [TestCase(false)]
    public void AnAnswerToASpellIsAnAttackWhenOthersDoNotAttack(bool isAnotherHit)
    {
        Happens(0, SniffEventType.SpellCast, Player, Npc);
        Happens(20, SniffEventType.CombatEnter);
        if (isAnotherHit)
            Happens(60000, SniffEventType.SpellCast, Player, Twin);

        Assert.That(Attack()?.Time, Is.EqualTo(isAnotherHit ? 20 : (long?)null));
    }

    [Test]
    public void WhoIsSummonedCanAttackAtOnce()
    {
        steps.Add(new SceneStep { Kind = SceneStepKind.Summon, Entry = Entry, Actor = Npc, SummonedActor = Beast, Time = 3000, Id = 8 });
        Happens(3000, SniffEventType.Spawn, Beast);
        Happens(3000, SniffEventType.CombatEnter, Beast);
        melee.Add(Beast, Player, Start + 5000);

        Assert.That(Attack(), Is.Not.Null.And.Property(nameof(SceneStep.Actor)).EqualTo(Beast).And.Property(nameof(SceneStep.Time)).EqualTo(3000));
    }

    [TestCase(Player, true)]
    [TestCase(Beast, false, Description = "it helps the player")]
    public void ItsFirstVictimTellsWhomItAttacks(string victim, bool attacks)
    {
        Happens(3500, SniffEventType.CombatEnter);
        melee.Add(Npc, victim, Start + 5000);

        Assert.That(Attack()?.Time, Is.EqualTo(attacks ? 3500 : (int?)null));
    }

    [Test]
    public void ThePlayerWhoHitsItBegins([Values] bool isSpell)
    {
        if (isSpell)
            Happens(3400, SniffEventType.SpellCast, Player, Npc);
        else
            melee.Add(Player, Npc, Start + 3500);
        Happens(3500, SniffEventType.CombatEnter);
        melee.Add(Npc, Player, Start + 3600);

        Assert.That(Attack(), Is.Null);
    }

    [TestCase(8000, true)]
    [TestCase(9000, false)]
    public void AFightLongAfterTheLastStepIsNoPartOfTheScene(int fight, bool attacks)
    {
        Happens(fight, SniffEventType.CombatEnter);
        melee.Add(Npc, Player, Start + fight);

        Assert.That(Attack() != null, Is.EqualTo(attacks));
    }

    [Test]
    public void WhoFightsAlreadyDoesNotBegin()
    {
        Happens(0, SniffEventType.CombatEnter);
        Happens(2000, SniffEventType.CombatExit);
        Happens(3000, SniffEventType.CombatEnter);
        melee.Add(Npc, Player, Start + 3100);
        Assert.That(Attack()?.Time, Is.EqualTo(3000), "it stopped before");

        Clear();
        Happens(0, SniffEventType.CombatEnter);
        melee.Add(Npc, Player, Start + 3100);
        Assert.That(Attack(), Is.Null);
    }

    [TestCase(true, false, true)]
    [TestCase(false, false, false, Description = "nobody asked it")]
    [TestCase(true, true, false, Description = "the other one began")]
    public void ItAttacksAnotherCreatureWhenThePlayerClicksIt(bool isClicked, bool isHitFirst, bool attacks)
    {
        events.Clear();
        if (isClicked)
            Happens(-300, SniffEventType.PlayerSpellClick);
        if (isHitFirst)
            melee.Add(Beast, Npc, Start - 100);
        Happens(0, SniffEventType.CombatEnter);
        Happens(0, SniffEventType.Chat);
        melee.Add(Npc, Beast, Start + 5000);

        Assert.That(Attack()?.TargetEntry, Is.EqualTo(attacks ? Objects[Beast].Entry : (uint?)null));
    }
}
