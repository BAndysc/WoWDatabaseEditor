using TheEngine.ECS;
using TheEngine.Utils;
using WDE.Common.Database;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers.Entities;
using WDE.MapRenderer.Utils;

namespace WDE.SniffRenderer.Rendering;

/// <summary>What the unit holds and what it rides on</summary>
public struct ReplayGear : IComponentData
{
    public uint MainHand, OffHand, Ranged;
    /// <summary>Creature entry or, when it is 0, the display id</summary>
    public uint MountCreature, MountDisplayId;

    public readonly bool HasMount => MountCreature != 0 || MountDisplayId != 0;
}

/// <summary>Gives units their weapons and mounts.</summary>
public sealed class ReplayGearSystem
{
    private readonly ReplayScene scene;
    private readonly ICachedDatabaseProvider databaseProvider;

    public ReplayGearSystem(ReplayScene scene, ICachedDatabaseProvider databaseProvider)
    {
        this.scene = scene;
        this.databaseProvider = databaseProvider;
    }

    public void Update(in ReplayClock clock)
    {
        foreach (var index in scene.Units)
        {
            var obj = scene.GetObject(index);
            var unit = scene.GetUnit(index);
            ref var gear = ref scene.Get<ReplayGear>(index);

            var mount = obj.Mount.GetValueAt(clock.Time);
            if (mount != (gear.MountCreature, gear.MountDisplayId))
            {
                (gear.MountCreature, gear.MountDisplayId) = mount;
                var displayId = mount.Creature > 0 ? databaseProvider.GetCachedCreatureTemplate(mount.Creature)?.GetRandomModel() : mount.DisplayId;
                if (displayId.HasValue)
                    unit.LoadMount(displayId.Value).FireAndForget();
            }

            var items = obj.VirtualItems.GetValueAt(clock.Time);
            if (items != (gear.MainHand, gear.OffHand, gear.Ranged))
            {
                (gear.MainHand, gear.OffHand, gear.Ranged) = items;
                unit.SetVirtualItem(0, items.MainHand, CancellationToken.None).FireAndForget();
                unit.SetVirtualItem(1, items.OffHand, CancellationToken.None).FireAndForget();
                unit.SetVirtualItem(2, items.Ranged, CancellationToken.None).FireAndForget();
            }
            unit.SetSheathState((SheathState)obj.SheathState.GetValueAt(clock.Time), clock.Steady);
        }
    }
}
