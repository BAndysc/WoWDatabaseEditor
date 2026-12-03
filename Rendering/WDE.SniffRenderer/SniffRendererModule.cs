using Prism.Events;
using Prism.Ioc;
using WDE.Common.Events;
using WDE.Module;

namespace WDE.SniffRenderer;

public class SniffRendererModule : ModuleBase
{
    public override void OnInitialized(IContainerProvider containerProvider)
    {
        base.OnInitialized(containerProvider);
        containerProvider.Resolve<IEventAggregator>()
            .GetEvent<AllModulesLoaded>()
            .Subscribe(() =>
                {
                },
                ThreadOption.PublisherThread,
                true);
    }
}