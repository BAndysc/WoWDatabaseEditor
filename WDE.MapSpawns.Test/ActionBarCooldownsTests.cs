extern alias parser;
using System;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using WDE.Common.Services;
using WDE.SniffRenderer.Rendering;
using Written = parser::WowPacketParser.Proto;

namespace WDE.MapSpawns.Test;

public class ActionBarCooldownsTests
{
    private const uint Beam = 100, Rocket = 101, Jump = 102;
    private const uint Weapons = 7, Global = 133;

    private static readonly Written.UniversalGuid Tank = SniffPackets.Vehicle(41954, 5);

    private static readonly Dictionary<uint, SpellButton> Spells = new()
    {
        [Beam] = new SpellButton { Cooldown = TimeSpan.FromSeconds(10), Category = Weapons, CategoryCooldown = TimeSpan.FromSeconds(3), GlobalCategory = Global, GlobalCooldown = TimeSpan.FromSeconds(1) },
        [Rocket] = new SpellButton { Category = Weapons, GlobalCategory = Global, GlobalCooldown = TimeSpan.FromSeconds(1) },
        [Jump] = new SpellButton { Cooldown = TimeSpan.FromSeconds(20), WaitsForEvent = true }
    };

    private static SniffPackets Sniff() => new SniffPackets()
        .Create(0, Tank, 100, 100, 10)
        .Add(1000, p =>
        {
            p.PetSpells = new Written.PacketPetSpells { Pet = Tank };
            p.PetSpells.Buttons.AddRange(new[]
            {
                new Written.PetActionButton { Position = 0, Kind = 8, Spell = Beam },
                new Written.PetActionButton { Position = 1, Kind = 9, Spell = Rocket },
                new Written.PetActionButton { Position = 2, Kind = 10, Spell = Jump },
                new Written.PetActionButton { Position = 3, Kind = 11 },
                new Written.PetActionButton { Position = 4, Kind = 7, Spell = 2 } // a command
            });
        });

    private static void Cast(Written.PacketHolder p, uint spell) =>
        p.SpellGo = new Written.PacketSpellGo { Data = new Written.PacketSpellData { Caster = Tank, Spell = spell } };

    private static Action<Written.PacketHolder> Cooldown(Written.SpellCooldownKind kind, uint spell, uint duration = 0) => p =>
    {
        p.SpellCooldown = new Written.PacketSpellCooldown { OfPet = true, Kind = kind };
        p.SpellCooldown.Cooldowns.Add(new Written.SpellCooldownEntry { Spell = spell, Duration = duration });
    };

    private static (long, long) Wait(SniffReplay replay, uint spell, long time)
    {
        var wait = new ActionBarCooldowns(replay, Spells).Find(replay.ActionBars.GetValueAt(time)!.Unit, spell, time);
        return (wait.Start, wait.End);
    }

    [Test]
    public void ABarHasOnlyItsSpells()
    {
        var replay = Sniff().Add(5000, p => p.PetSpells = new Written.PacketPetSpells()).Build();

        Assert.That(replay.ActionBars.GetValueAt(2000)!.Buttons.Select(b => (b.Position, b.Spell)), Is.EqualTo(new[] { (0, Beam), (1, Rocket), (2, Jump) }));
        Assert.That((replay.ActionBars.GetValueAt(500), replay.ActionBars.GetValueAt(5000)), Is.EqualTo(((SniffActionBar?)null, (SniffActionBar?)null)));
    }

    [Test]
    public void ACastMakesItsCategoryWait()
    {
        var replay = Sniff().Add(2000, p => Cast(p, Beam)).Build();

        Assert.That(Wait(replay, Beam, 2500), Is.EqualTo((2000L, 12000L)));
        Assert.That(Wait(replay, Rocket, 2500), Is.EqualTo((2000L, 5000L)));
        Assert.That(Wait(replay, Jump, 2500), Is.EqualTo((0L, 0L)));
    }

    [Test]
    public void AShortWaitDoesNotEndALongOne()
    {
        var replay = Sniff().Add(2000, p => Cast(p, Beam)).Add(6000, p => Cast(p, Rocket)).Build();

        Assert.That(Wait(replay, Beam, 6500), Is.EqualTo((2000L, 12000L)));
        Assert.That(Wait(replay, Rocket, 6500), Is.EqualTo((6000L, 7000L)));
    }

    [Test]
    public void WhatTheServerTellsHasTheLastWord()
    {
        var replay = Sniff()
            .Add(2000, p => Cast(p, Beam))
            .Add(2000, Cooldown(Written.SpellCooldownKind.CooldownTold, Beam, 4000))
            .Add(3000, Cooldown(Written.SpellCooldownKind.CooldownCleared, Beam))
            .Build();

        Assert.That(Wait(replay, Beam, 2500), Is.EqualTo((2000L, 6000L)));
        Assert.That(Wait(replay, Beam, 3500), Is.EqualTo((3000L, 3000L)));
    }

    [Test]
    public void SomeCooldownsBeginWhenTheServerSaysSo()
    {
        var replay = Sniff()
            .Add(2000, p => Cast(p, Jump))
            .Add(4000, Cooldown(Written.SpellCooldownKind.CooldownBegins, Jump))
            .Build();

        Assert.That(Wait(replay, Jump, 3000), Is.EqualTo((0L, 0L)));
        Assert.That(Wait(replay, Jump, 4500), Is.EqualTo((4000L, 24000L)));
    }

    [Test]
    public void AButtonIsPressedForAMoment()
    {
        var replay = Sniff().Add(2000, p => Cast(p, Beam)).Build();
        var cooldowns = new ActionBarCooldowns(replay, Spells);
        var unit = replay.ActionBars.GetValueAt(2000)!.Unit;

        Assert.That((cooldowns.IsPressed(unit, Beam, 1999, 300), cooldowns.IsPressed(unit, Beam, 2100, 300), cooldowns.IsPressed(unit, Beam, 2300, 300),
            cooldowns.IsPressed(unit, Rocket, 2100, 300)), Is.EqualTo((false, true, false, false)));
    }
}
