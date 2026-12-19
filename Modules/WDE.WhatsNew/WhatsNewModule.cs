using System;
using Avalonia.Threading;
using Prism.Events;
using Prism.Ioc;
using WDE.Common.Events;
using WDE.Common.Services;
using WDE.Module;
using WDE.Module.Attributes;

namespace WDE.WhatsNew;

[AutoRegister]
public class WhatsNewModule : ModuleBase
{
    public override void OnInitialized(IContainerProvider containerProvider)
    {
        base.OnInitialized(containerProvider);
        containerProvider.Resolve<IEventAggregator>().GetEvent<AllModulesLoaded>()
            .Subscribe(() =>
            {
                // after the other start-up documents (quick start, the updater's changelog), so this tab is the one in front
                DispatcherTimer.RunOnce(() =>
                {
                    containerProvider.Resolve<IWhatsNewService>().OpenIfNotSeen();
                }, TimeSpan.FromMilliseconds(1));
            }, true);
    }
}
