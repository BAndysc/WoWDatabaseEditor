using System.Linq;
using NUnit.Framework;
using WDE.PacketViewer.Extraction.Verification;

namespace WDE.PacketViewer.Test.Extraction;

public class SpawnScriptsTests
{
    private const uint Entry = 29374, Beam = 54430, Other = 1;

    [Test]
    public void WhatTheScriptOfASpawnDoesIsTold()
    {
        var script = new ScriptedCreature { Origin = ScriptOrigin.Database, Events = 1 };
        script.Auras.Add(Beam);
        var verification = new CreatureVerification
        {
            Origin = ScriptOrigin.Database, Events = 0, Fights = 0, Deaths = 0, Score = null, Confirmed = 0, Plausible = 0, WithReservation = 0, NotCompared = 0, Checks = [], Notes = [],
            Missing = [new MissingInScript { What = "beam", Spell = Beam }, new MissingInScript { What = "other", Spell = Other }]
        };

        var explained = SpawnScripts.Explain(Entry, [113876, 113879], [new SpawnScripts.SpawnScript(113876, script)], verification);

        Assert.That(explained.Missing.Select(m => m.InScriptsOfSpawns), Is.EqualTo(new[] { new uint[] { 113876 }, null }));
        Assert.That(explained.Notes.Single(), Does.Contain("113876, 113879"));
    }
}
