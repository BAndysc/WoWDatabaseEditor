using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Combat;
using WDE.PacketViewer.Mcp.SniffEvents;
using WDE.PacketViewer.Processing.Processors;
using WDE.PacketViewer.Processing.Processors.Utils;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class CombatObserverTests
{
    private const uint Entry = 7, Cleave = 100, Rush = 200, Charge = 300;
    private readonly SniffEventCollector sniff = new(Substitute.For<IWaypointProcessor>(), Substitute.For<IChatEmoteSoundProcessor>(), Substitute.For<IRandomMovementDetector>(),
        Substitute.For<IDespawnDetector>(), Substitute.For<ISpellCastProcessor>(), Substitute.For<IAuraSlotTracker>(), Substitute.For<IUpdateObjectFollower>(), Substitute.For<IPlayerGuidFollower>());

    private void Add(SniffEventType type, long time, uint? spell = null, uint? castTime = null, string guid = "a") => sniff.Events.Add(new SniffEvent
    {
        Type = type, TimeMs = time, Packet = sniff.Events.Count, Guid = guid, Entry = Entry, ObjectType = UniversalHighGuid.Creature, Spell = spell, CastTimeMs = castTime
    });

    private CombatRecord Observe() => new CombatObserver(Substitute.For<ICachedDatabaseProvider>(), Substitute.For<IDbcSpellService>()).Observe([sniff], null, default).Single();

    [SetUp]
    public void Clear() => sniff.Events.Clear();

    [Test]
    public void ASwingWhichDoesNotComeIsNoSecondCast()
    {
        Add(SniffEventType.CombatEnter, 0);
        Add(SniffEventType.SpellCastStart, 3000, Cleave, 0);
        Add(SniffEventType.SpellCastStart, 4240, Cleave, 0);
        Add(SniffEventType.SpellCast, 4500, Cleave);
        Add(SniffEventType.SpellCastStart, 15000, Cleave, 0);
        Assert.That(Observe().Spells[Cleave].Repeat, Is.EqualTo(new[] { 12000 }));
    }

    [Test]
    public void ASpellOfAnotherSpellIsLeftOut()
    {
        foreach (var guid in new[] { "a", "b", "c" })
        {
            Add(SniffEventType.CombatEnter, 0, guid: guid);
            Add(SniffEventType.SpellCast, 2000, Rush, guid: guid);
            Add(SniffEventType.SpellCastStart, 2002, Charge, 850, guid);
        }
        var record = Observe();
        Assert.That(record.Spells.Keys, Is.EqualTo(new[] { Rush }));
        Assert.That(record.FollowingSpells, Is.EqualTo(new Dictionary<uint, uint> { [Charge] = Rush }));
    }
}
