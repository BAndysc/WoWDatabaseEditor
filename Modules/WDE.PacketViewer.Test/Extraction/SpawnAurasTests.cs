using System;
using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.PacketViewer.Extraction.Drafts;
using WDE.PacketViewer.Mcp.SniffEvents;
using WowPacketParser.Proto;

namespace WDE.PacketViewer.Test.Extraction;

public class SpawnAurasTests
{
    private const uint Spirit = 30143, Look = 36545, Shield = 100;
    private readonly IDbcSpellService spells = Substitute.For<IDbcSpellService>();

    [SetUp]
    public void Setup()
    {
        foreach (var spell in new[] { Look, Shield })
        {
            spells.Exists(spell).Returns(true);
            spells.GetSpellDuration(spell).Returns(spell == Look ? TimeSpan.MaxValue : TimeSpan.FromSeconds(5));
            spells.GetSpellEffectsCount(spell).Returns(1);
            spells.GetSpellEffectType(spell, 0).Returns(SpellEffectType.ApplyAura);
        }
    }

    private static IEnumerable<SniffEvent> Spawn(string guid, long time, params uint[] casts) =>
        casts.Select(spell => new SniffEvent { Type = SniffEventType.SpellCast, Guid = guid, Entry = Spirit, TimeMs = time + 10, Spell = spell, ObjectType = UniversalHighGuid.Creature })
            .Prepend(new SniffEvent { Type = SniffEventType.Spawn, Guid = guid, Entry = Spirit, TimeMs = time, ObjectType = UniversalHighGuid.Creature });

    private static List<SceneStep> Scene() =>
    [
        new() { Kind = SceneStepKind.Cast, Entry = Spirit, Actor = "a", Id = Look, TargetsSelf = true, AppearedAt = 0, Time = 10, StartsWithSummon = true },
        new() { Kind = SceneStepKind.Cast, Entry = Spirit, Actor = "a", Id = Shield, TargetsSelf = true, AppearedAt = 0, Time = 10 },
        new() { Kind = SceneStepKind.Despawn, Entry = Spirit, Actor = "a", AppearedAt = 0, Time = 9000 }
    ];

    [Test]
    public void AnEndlessAuraOfEachSpawnIsForTheAddon()
    {
        var steps = Scene();
        Assert.That(SpawnAuras.Remove(steps, [.. Spawn("a", 1000, Look, Shield), .. Spawn("b", 5000, Look, Shield)], spells).Single(), Does.Contain("creature_template_addon"));
        Assert.That(steps.Select(s => (s.Kind, s.Id, s.StartsWithSummon)), Is.EqualTo(new[] { (SceneStepKind.Cast, Shield, true), (SceneStepKind.Despawn, 0u, false) }));
    }

    [Test]
    public void ItIsForAllActorsOfTheEntry()
    {
        List<SceneStep> steps = [.. Scene(), new() { Kind = SceneStepKind.Cast, Entry = Spirit, Actor = "b", Id = Look, TargetsSelf = true, AppearedAt = 4000, Time = 4010 }];
        Assert.That(SpawnAuras.Remove(steps, [.. Spawn("a", 1000, Look), .. Spawn("b", 5000, Look)], spells).Count(), Is.EqualTo(1));
        Assert.That(steps.Any(s => s.Id == Look), Is.False);
    }

    /// <summary>It finds e.g. the shackles on its own: as an aura of its own it would not.</summary>
    [TestCase("a", false)]
    [TestCase("shackles", true)]
    public void ASpellOnSomebodyElseIsNoAura(string target, bool stays)
    {
        var steps = Scene();
        List<SniffEvent> events = [.. Spawn("a", 1000, Look), .. Spawn("a", 5000, Look)];
        foreach (var cast in events.Where(e => e.Type == SniffEventType.SpellCast))
            cast.Targets = [target];
        _ = SpawnAuras.Remove(steps, events, spells).ToList();
        Assert.That(steps.Any(s => s.Id == Look), Is.EqualTo(stays));
    }

    [Test]
    public void AnAuraOfOnlyThisOneIsOfTheScene()
    {
        var steps = Scene();
        Assert.That(SpawnAuras.Remove(steps, [.. Spawn("a", 1000, Look), .. Spawn("b", 5000)], spells), Is.Empty);
        Assert.That(steps, Has.Count.EqualTo(3));
    }
}
