using System.Runtime.CompilerServices;
using Prism.Events;
using Prism.Ioc;
using WDE.CMangosConditions.Models;
using WDE.Common.Events;
using WDE.Module;

[assembly: InternalsVisibleTo("WDE.CMangosConditions.Avalonia")]
[assembly: InternalsVisibleTo("WDE.CMangosConditions.Test")]
namespace WDE.CMangosConditions
{
    public class CMangosConditionsModule : ModuleBase
    {
        public override void OnInitialized(IContainerProvider containerProvider)
        {
            base.OnInitialized(containerProvider);
            // any save that may add or change a condition_id reference (gossip, vendors, loot, dbscripts, table_change,
            // raw SQL) drops the cached set of directly referenced conditions
            containerProvider.Resolve<IEventAggregator>().GetEvent<DatabaseTableChanged>()
                .Subscribe(table => MangosConditionSharing.OnTableChanged(table.Table), true);
        }
    }
}
