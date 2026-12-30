using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Extraction.Verification;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class TriggerOccurrencesTests
{
    private const uint Entry = 7, OtherEntry = 8, Spell = 200, Quest = 100, Menu = 300;
    private const string Actor = "actor", Twin = "twin", Other = "other", Player = "player";

    private static readonly IReadOnlyDictionary<string, SniffObjectInfo> Objects = new Dictionary<string, SniffObjectInfo>
    {
        [Actor] = new() { Guid = Actor, Entry = Entry }, [Twin] = new() { Guid = Twin, Entry = Entry, CreatedBySpell = Spell }, [Other] = new() { Guid = Other, Entry = OtherEntry }
    };

    private static List<TriggerOccurrence> Find(ScriptedTrigger trigger, params List<SniffEvent> events) => TriggerOccurrences.Find(trigger, events, Entry, Objects);

    [Test]
    public void ASpellHitsEachTarget()
    {
        var cast = new SniffEvent { Type = SniffEventType.SpellCast, TimeMs = 1000, Packet = 1, Guid = Player, ObjectType = UniversalHighGuid.Player, Spell = Spell, Target = Actor, Targets = [Actor, Twin, Other] };
        Assert.That(Find(new ScriptedTrigger(SceneTriggerKind.UseItem, Spell), cast).Select(o => o.Actor), Is.EquivalentTo(new[] { Actor, Twin }));
        Assert.That(Find(new ScriptedTrigger(SceneTriggerKind.UseItem, Spell + 1), cast), Is.Empty);
    }

    [TestCase(true, 1)]
    [TestCase(false, 2)]
    public void OnlyASummonIsSummoned(bool onlySummons, int count)
    {
        SniffEvent Spawn(string guid) => new() { Type = SniffEventType.Spawn, TimeMs = 1000, Packet = 1, Guid = guid, Entry = Entry, ObjectType = UniversalHighGuid.Creature };
        Assert.That(Find(new ScriptedTrigger(SceneTriggerKind.Spawn) { OnlySummons = onlySummons }, Spawn(Actor), Spawn(Twin)), Has.Count.EqualTo(count));
    }

    [TestCase(0, 3)]
    [TestCase(15000, 2)]
    [TestCase(long.MaxValue, 1)]
    public void ItRestsBeforeItStartsAgain(long rest, int count)
    {
        SniffEvent Hit(long time) => new() { Type = SniffEventType.SpellCast, TimeMs = time, Packet = 1, Guid = Player, ObjectType = UniversalHighGuid.Player, Spell = Spell, Target = Actor };
        Assert.That(Find(new ScriptedTrigger(SceneTriggerKind.UseItem, Spell) { RestMs = rest }, Hit(1000), Hit(11000), Hit(21000)), Has.Count.EqualTo(count));
    }

    [Test]
    public void AnEventOfTheHealthIsOnceInAFight()
    {
        SniffEvent Of(long time, float health, SniffEventType type = SniffEventType.SpellCast) => new() { Type = type, TimeMs = time, Packet = 1, Guid = Actor, Entry = Entry, ObjectType = UniversalHighGuid.Creature, HealthPct = health };
        var found = Find(new ScriptedTrigger(SceneTriggerKind.LowHealth) { HealthPct = 30, RestMs = long.MaxValue },
            Of(1000, 80), Of(5000, 25), Of(9000, 20), Of(12000, 20, SniffEventType.CombatExit), Of(60000, 28), Of(65000, 20));
        Assert.That(found.Select(f => f.TimeMs), Is.EqualTo(new[] { 5000L, 60000L }));
    }

    [Test]
    public void AFightBeginsOnce()
    {
        SniffEvent Aggro(SniffEventType type, long time) => new() { Type = type, TimeMs = time, Packet = 1, Guid = Actor, Entry = Entry, ObjectType = UniversalHighGuid.Creature };
        Assert.That(Find(new ScriptedTrigger(SceneTriggerKind.Aggro), Aggro(SniffEventType.AiReaction, 1000), Aggro(SniffEventType.CombatEnter, 1100), Aggro(SniffEventType.CombatEnter, 60000)), Has.Count.EqualTo(2));
    }

    [Test]
    public void AQuestHasNoActor()
    {
        var accept = new SniffEvent { Type = SniffEventType.QuestAccept, TimeMs = 1000, Packet = 1, Quest = Quest };
        Assert.That(Find(new ScriptedTrigger(SceneTriggerKind.QuestAccept, Quest), accept), Is.EqualTo(new[] { new TriggerOccurrence(null, 1000) }));
        Assert.That(Find(new ScriptedTrigger(SceneTriggerKind.QuestReward, Quest), accept), Is.Empty);
    }

    [Test]
    public void AGossipOptionIsOfItsCreature()
    {
        SniffEvent Select(string guid, uint entry, uint option) => new() { Type = SniffEventType.GossipSelect, TimeMs = 1000, Packet = 1, Guid = guid, Entry = entry, Id = Menu, OptionId = option, ObjectType = UniversalHighGuid.Creature };
        var trigger = new ScriptedTrigger(SceneTriggerKind.GossipSelect, Menu, 1);
        Assert.That(Find(trigger, Select(Actor, Entry, 1), Select(Actor, Entry, 0), Select(Other, OtherEntry, 1)), Is.EqualTo(new[] { new TriggerOccurrence(Actor, 1000) }));
    }
}
