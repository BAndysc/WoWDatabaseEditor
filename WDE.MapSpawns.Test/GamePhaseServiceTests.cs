using System.Collections.Generic;
using System.Linq;
using NSubstitute;
using NUnit.Framework;
using Prism.Events;
using WDE.Common.CoreVersion;
using WDE.Common.DBC;
using WDE.Common.DBC.Structs;
using WDE.Common.Utils;
using WDE.MapSpawns.Models;
using WDE.QueryGenerators.Base;

namespace WDE.MapSpawns.Test;

// which spawns the 3D view draws for the active phases (cores with PhaseId + PhaseGroup columns)
public class GamePhaseServiceTests
{
    private GamePhaseService service = null!;

    [SetUp]
    public void Setup()
    {
        var dbcStore = Substitute.For<IDbcStore>();
        dbcStore.PhaseStore.Returns(new Dictionary<long, string> { [169] = "Default", [226] = "Westfall", [300] = "Other" });
        var phaseStore = Substitute.For<IPhaseStore>();
        phaseStore.GetPhaseXPhaseGroupById(5).Returns(new PhaseXPhaseGroup(5, new ushort[] { 300 }));
        var core = Substitute.For<ICurrentCoreVersion>();
        phaseStore.GetPhaseXPhaseGroupById(6).Returns(new PhaseXPhaseGroup(6, new ushort[] { 169, 300 }));
        core.Current.PhasingType.Returns(PhasingType.PhaseIds);
        service = new GamePhaseService(dbcStore, phaseStore, new EventAggregator(), core, Enumerable.Empty<ISpawnPhaseProvider>());
    }

    private void Activate(params uint[] ids)
    {
        foreach (var phase in service.Phases)
            phase.Active = ids.Contains(phase.Entry);
    }

    [Test]
    public void PhasedSpawnWithGroupZero_VisibleWhenItsPhaseIsActive()
    {
        // what a TrinityCore master row loads: PhaseId 226, PhaseGroup 0 (was hidden exactly when 226 was active)
        Activate(226);
        Assert.IsTrue(service.IsPhaseActive(new SmallReadOnlyList<int>(226), 0));
        Activate();
        Assert.IsFalse(service.IsPhaseActive(new SmallReadOnlyList<int>(226), 0));
    }

    [Test]
    public void UnphasedSpawn_VisibleWithoutPhasesOrInTheDefaultPhase()
    {
        Activate();
        Assert.IsTrue(service.IsPhaseActive(new SmallReadOnlyList<int>(0), 0));
        Activate(226);
        Assert.IsFalse(service.IsPhaseActive(new SmallReadOnlyList<int>(0), 0));
        Activate(226, 169);
        Assert.IsTrue(service.IsPhaseActive(new SmallReadOnlyList<int>(0), 0));
    }

    [Test]
    public void PhasesOfTheDatabase_AreAddedAndNamed()
    {
        var core = Substitute.For<ICurrentCoreVersion>();
        core.Current.PhasingType.Returns(PhasingType.PhaseIds);
        var dbcStore = Substitute.For<IDbcStore>();
        dbcStore.PhaseStore.Returns(new Dictionary<long, string> { [226] = "Phase 226" });
        var provider = Substitute.For<ISpawnPhaseProvider>();
        provider.GetNames().Returns(new Dictionary<uint, string> { [226] = "Westfall", [264] = "Forsaken" });
        var phases = new GamePhaseService(dbcStore, Substitute.For<IPhaseStore>(), new EventAggregator(), core, new[] { provider });
        Assert.That(phases.GetAllPhases().Select(p => p.Name), Is.EqualTo(new[] { "Westfall", "Forsaken" }));
    }

    [Test]
    public void NoPhasing_HasNoPhases()
    {
        var core = Substitute.For<ICurrentCoreVersion>();
        core.Current.PhasingType.Returns(PhasingType.NoPhasing);
        var phases = new GamePhaseService(Substitute.For<IDbcStore>(), Substitute.For<IPhaseStore>(), new EventAggregator(), core, Enumerable.Empty<ISpawnPhaseProvider>());
        Assert.That(phases.Phases, Is.Empty);
        Assert.That(phases.IsPhaseActive(null, null), Is.True);
    }

    [Test]
    public void PhaseGroup_VisibleWhenAnyOfItsPhasesIsActive()
    {
        Activate(300);
        Assert.IsTrue(service.IsPhaseActive(new SmallReadOnlyList<int>(0), 5));
        Activate(226);
        Assert.IsFalse(service.IsPhaseActive(new SmallReadOnlyList<int>(0), 5));
    }

    [Test]
    public void PhaseGroupWithTheDefaultPhase_VisibleWithoutPhases()
    {
        Activate();
        Assert.IsTrue(service.IsPhaseActive(new SmallReadOnlyList<int>(0), 6));
        Assert.IsFalse(service.IsPhaseActive(new SmallReadOnlyList<int>(0), 5));
        Activate(226);
        Assert.IsFalse(service.IsPhaseActive(new SmallReadOnlyList<int>(0), 6));
    }

    [Test]
    public void CoreWithoutPhaseColumns_AlwaysVisible()
    {
        Activate(226);
        Assert.IsTrue(service.IsPhaseActive(null, null));
    }
}
