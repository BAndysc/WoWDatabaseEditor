using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;
using WDE.MapSpawns.Models;
using WDE.SniffRenderer.Rendering;

namespace WDE.MapSpawns.Test;

public class SniffedSpawnsTests
{
    private const uint Tent = 203431;
    private const uint Soldier = 41283;

    private static (SpawnRef, PlacedEntry) Spawn(bool isCreature, uint guid, uint entry, float x) =>
        (new SpawnRef(isCreature, guid), new PlacedEntry(isCreature, entry, new Vector3(x, 0, 0)));

    private static PlacedEntry Seen(bool isCreature, uint entry, float x) => new(isCreature, entry, new Vector3(x, 0, 0));

    [Test]
    public void AnObjectHasToStandOnTheSpot()
    {
        var found = SniffedSpawns.Find([Spawn(false, 1, Tent, 0), Spawn(false, 2, Tent, 20), Spawn(false, 3, Tent + 1, 0), Spawn(true, 1, Tent, 0)],
            [Seen(false, Tent, 0.5f), Seen(false, Tent, 15)]);
        Assert.That(found, Is.EquivalentTo(new[] { new SpawnRef(false, 1) }));
    }

    [Test]
    public void WhoComesBackIsTheSameSpawn()
    {
        var found = SniffedSpawns.Find([Spawn(true, 1, Soldier, 0), Spawn(true, 2, Soldier, 20)], [Seen(true, Soldier, 0), Seen(true, Soldier, 1)]);
        Assert.That(found, Is.EquivalentTo(new[] { new SpawnRef(true, 1) }));
    }

    [Test]
    public void WhoWasSeenOnItsWayIsTheNearestOneLeft()
    {
        var found = SniffedSpawns.Find([Spawn(true, 1, Soldier, 0), Spawn(true, 2, Soldier, 40), Spawn(true, 3, Soldier, 200)],
            [Seen(true, Soldier, 15), Seen(true, Soldier, 1)]);
        Assert.That(found, Is.EquivalentTo(new[] { new SpawnRef(true, 1), new SpawnRef(true, 2) }));
    }

    [Test]
    public void EachOwnerReplacesItsOwnSpawns()
    {
        var replaced = new ReplacedSpawns();
        var (first, second) = (new object(), new object());
        replaced.Set(first, new HashSet<SpawnRef> { new(true, 1) });
        replaced.Set(second, new HashSet<SpawnRef> { new(true, 2) });
        replaced.Set(first, null);
        Assert.That((replaced.Contains(new(true, 1)), replaced.Contains(new(true, 2))), Is.EqualTo((false, true)));

        int revision = replaced.Revision;
        replaced.Set(first, null);
        Assert.That(replaced.Revision, Is.EqualTo(revision));
    }
}
