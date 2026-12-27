using System;
using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.DBC.Structs;
using WDE.Common.Tasks;
using WDE.Common.Utils;
using WDE.MapSpawns.Models;
using WDE.MapSpawns.Models.Phases;
using WDE.MapSpawns.ViewModels;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Test;

public class SpawnPhaseTests
{
    private IWorldSpawnEditService edit = null!;

    [SetUp]
    public void SetUp() => edit = Substitute.For<IWorldSpawnEditService>();

    private static CreatureSpawnInstance Spawn(uint? mask, int? id, int? group)
    {
        var data = Substitute.For<ICreature>();
        data.PhaseMask.Returns(mask);
        data.PhaseId.Returns(id is { } value ? new SmallReadOnlyList<int>(value) : (SmallReadOnlyList<int>?)null);
        data.PhaseGroup.Returns(group);
        return new CreatureSpawnInstance(data, Substitute.For<ICreatureTemplate>());
    }

    private SpawnPhaseService Service(string? maskColumn, uint defaultPhase)
    {
        var provider = Substitute.For<ISpawnPhaseProvider>();
        provider.MaskColumn.Returns(maskColumn);
        provider.DefaultPhase.Returns(defaultPhase);
        var store = Substitute.For<IPhaseStore>();
        store.GetPhaseXPhaseGroupById(5).Returns(new PhaseXPhaseGroup(5, new ushort[] { 300, 301 }));
        return new SpawnPhaseService(Substitute.For<IGamePhaseService>(), edit, Substitute.For<ISpawnsContainer>(), store,
            Substitute.For<IMainThread>(), new[] { provider }, Enumerable.Empty<IPhaseAreaProvider>());
    }

    [Test]
    public void UnsavedPhaseIsUsedUntilUndone()
    {
        var spawn = Spawn(null, 170, 0);
        spawn.SetPendingPhase(new PendingPhase(null, 171, null));
        Assert.That(spawn.Phase, Is.EqualTo(new SpawnPhase(0, 171, 0)));
        spawn.SetPendingPhase(null);
        Assert.That(spawn.Phase, Is.EqualTo(new SpawnPhase(0, 170, 0)));
    }

    [Test]
    public void SavedPhaseStays()
    {
        var spawn = Spawn(null, 170, 0);
        spawn.SetPendingPhase(new PendingPhase(null, 0, 5));
        spawn.PhaseSaved();
        Assert.That(spawn.HasPendingPhase, Is.False);
        Assert.That(spawn.Phase, Is.EqualTo(new SpawnPhase(0, 0, 5)));
        // the next edit is undone to what was saved
        spawn.SetPendingPhase(new PendingPhase(null, 180, 0));
        spawn.SetPendingPhase(null);
        Assert.That(spawn.Phase, Is.EqualTo(new SpawnPhase(0, 0, 5)));
    }

    [Test]
    public void VisibilityFollowsTheUnsavedPhase()
    {
        var game = Substitute.For<IGamePhaseService>();
        game.PhaseMaskOverlaps(2).Returns(true);
        var spawn = Spawn(1, null, null);
        Assert.That(spawn.IsVisibleInPhase(game), Is.False);
        spawn.SetPendingPhase(new PendingPhase(2, null, null));
        Assert.That(spawn.IsVisibleInPhase(game), Is.True);
    }

    [Test]
    public void PhasesOfIds()
    {
        var service = Service(null, 169);
        Assert.That(service.PhasesOf(new SpawnPhase(0, 169, 0)), Is.Empty);
        Assert.That(service.PhasesOf(new SpawnPhase(0, 0, 0)), Is.Empty);
        Assert.That(service.PhasesOf(new SpawnPhase(0, 170, 5)), Is.EqualTo(new uint[] { 170 }));
        Assert.That(service.PhasesOf(new SpawnPhase(0, 0, 5)), Is.EqualTo(new uint[] { 300, 301 }));
    }

    [Test]
    public void PhasesOfMask()
    {
        var service = Service("phaseMask", 1);
        Assert.That(service.IsDefault(new SpawnPhase(1, 0, 0)), Is.True);
        Assert.That(service.PhasesOf(new SpawnPhase(5, 0, 0)), Is.EqualTo(new uint[] { 1, 4 }));
    }

    [Test]
    public void NewSpawnsGetTheWorkingPhase()
    {
        var service = Service(null, 0);
        service.WorkingPhase = 170;
        Assert.That(edit.PhaseOfNewSpawns, Is.EqualTo(new SpawnPhase(0, 170, 0)));
        service.WorkingPhase = null;
        Assert.That(edit.PhaseOfNewSpawns, Is.Null);
    }
}
