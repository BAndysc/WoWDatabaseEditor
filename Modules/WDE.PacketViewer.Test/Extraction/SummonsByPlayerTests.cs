using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SummonsByPlayerTests
{
    private const uint Jokkum = 30331, Veranus = 30393, Order = 56650, Summons = 56649;
    private const long Start = 5000;
    private const int OrderPacket = 36;

    private static string ActorOf(uint entry) => $"guid of {entry}";

    private static SniffEvent OfPlayer(SniffEventType type, long time, uint spell) => new()
        { Type = type, Packet = 57, TimeMs = Start + time, Spell = spell, ObjectType = UniversalHighGuid.Player, Guid = "player" };

    private static (List<SceneStep> Steps, List<string> Notes) Add(uint order, params SniffEvent[] events) => Add(order, Substitute.For<IDbcSpellService>(), events);

    private static (List<SceneStep> Steps, List<string> Notes) Add(uint order, IDbcSpellService spells, params SniffEvent[] events)
    {
        var objects = new[] { Jokkum, Veranus }.ToDictionary(ActorOf,
            entry => new SniffObjectInfo { Guid = ActorOf(entry), ObjectType = UniversalHighGuid.Creature, Entry = entry, CreatedBySpell = entry == Veranus ? Summons : null });
        List<SceneStep> steps =
        [
            new() { Kind = SceneStepKind.Talk, Entry = Jokkum, Actor = ActorOf(Jokkum), Time = 0, Text = "Hold on!" },
            new() { Kind = SceneStepKind.Cast, Entry = Jokkum, Actor = ActorOf(Jokkum), Time = 44_000, Id = order, Packet = OrderPacket - 1, TargetsPlayer = true },
            new() { Kind = SceneStepKind.Move, Entry = Veranus, Actor = ActorOf(Veranus), Time = 44_000, AppearedAt = 44_006 }
        ];
        var ordered = new SniffEvent { Type = SniffEventType.SpellCast, Packet = OrderPacket, TimeMs = Start + 44_000, Spell = order, ObjectType = UniversalHighGuid.Creature, Guid = ActorOf(Jokkum), Entry = Jokkum, Targets = ["player"] };
        var notes = new List<string>();
        SummonsByPlayer.Add(steps, Start, [ActorOf(Jokkum), ActorOf(Veranus)], objects, [.. events.Append(ordered).OrderBy(e => e.TimeMs)], spells, notes);
        return (steps, notes);
    }

    [TestCase(-1200, 3, Description = "the scene begins while the player still casts")]
    [TestCase(-60_000, 4, Description = "that was another time")]
    public void AnItemUsedRightBeforeTheSceneIsNoScript(long usedAt, int steps) =>
        Assert.That(Add(Order, OfPlayer(SniffEventType.PlayerUseItem, usedAt, Summons), OfPlayer(SniffEventType.SpellCast, 600, Summons)).Steps, Has.Count.EqualTo(steps));

    [TestCase(Order, true)]
    [TestCase(Order + 1, false, Description = "the cast is no step of the scene")]
    public void WhoMakesThePlayerSummonTheMainActorBeginsTheScene(uint step, bool isCaller)
    {
        SniffEvent[] events =
        [
            new() { Type = SniffEventType.SpellCast, Packet = 1, TimeMs = Start, Spell = Order, ObjectType = UniversalHighGuid.Creature, Guid = ActorOf(Jokkum), Entry = Jokkum, Targets = ["player"] },
            OfPlayer(SniffEventType.SpellCast, 0, Summons),
            new() { Type = SniffEventType.Spawn, Packet = 60, TimeMs = Start, ObjectType = UniversalHighGuid.Creature, Guid = ActorOf(Veranus), Entry = Veranus }
        ];
        var objects = new[] { Jokkum, Veranus }.ToDictionary(ActorOf,
            entry => new SniffObjectInfo { Guid = ActorOf(entry), Entry = entry, FirstPacket = entry == Veranus ? 60 : 1, CreatedBySpell = entry == Veranus ? Summons : null });
        List<SceneStep> steps = [new() { Kind = SceneStepKind.Cast, Entry = Jokkum, Actor = ActorOf(Jokkum), Time = 0, Id = step, TargetsPlayer = true }];

        Assert.That(SummonsByPlayer.CallerOf(steps, Start, ActorOf(Veranus), objects, events), Is.EqualTo(isCaller ? ActorOf(Jokkum) : null));
        Assert.That(SummonsByPlayer.CallerOf(steps, Start, ActorOf(Jokkum), objects, events), Is.Null);
    }

    [Test]
    public void TheScriptMakesThePlayerCastWhatSummonsAnActor()
    {
        var (steps, notes) = Add(Order, OfPlayer(SniffEventType.SpellCast, 44_003, Summons));
        Assert.That(steps.Select(s => (s.Kind, s.Entry, s.Id, s.Time)).ElementAt(2), Is.EqualTo((SceneStepKind.PlayerCast, Jokkum, Summons, 44_000L)), "before the summoned one acts");
        Assert.That(notes.Single(), Does.Contain($"{Order}").And.Contain("spell_script_names"));
        Assert.That(SceneNotes.OfLateActors([], steps, new Dictionary<string, SniffObjectInfo> { [ActorOf(Veranus)] = new() { Guid = ActorOf(Veranus), Entry = Veranus, CreatedBySpell = Summons } },
            Substitute.For<IDbcSpellService>()), Is.Empty);
    }

    [Test]
    public void ASpellWhichForcesThePlayerNeedsNoScript()
    {
        var spells = Substitute.For<IDbcSpellService>();
        spells.Exists(Order).Returns(true);
        spells.GetSpellEffectsCount(Order).Returns(1);
        spells.GetSpellEffectTriggerSpell(Order, 0).Returns(Summons);
        Assert.That(Add(Order, spells, OfPlayer(SniffEventType.SpellCast, 44_003, Summons)).Steps, Has.Count.EqualTo(3));
    }

    [Test]
    public void WhoIsSummonedWithAnItemIsNotOfTheScript() =>
        Assert.That(Add(Order, OfPlayer(SniffEventType.PlayerUseItem, 43_900, Summons), OfPlayer(SniffEventType.SpellCast, 44_003, Summons)).Steps, Has.Count.EqualTo(3));

    [Test]
    public void AnActorWhoSummonsItNeedsNoPlayer() => Assert.That(Add(Summons, OfPlayer(SniffEventType.SpellCast, 44_003, Summons)).Steps, Has.Count.EqualTo(3));
}
