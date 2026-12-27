using Prism.Events;
using Prism.Ioc;
using WDE.Common.Events;
using WDE.Module;
using WDE.Module.Attributes;
using WDE.SpellInfo.Services;

namespace WDE.SpellInfo;

[AutoRegister]
public class SpellInfoModule : ModuleBase
{
    public override void OnInitialized(IContainerProvider containerProvider)
    {
        base.OnInitialized(containerProvider);
        // whoever shows a spell somewhere (e.g. the 3D view) can ask for its page without knowing this module
        containerProvider.Resolve<IEventAggregator>()
            .GetEvent<ShowSpellInfoEvent>()
            .Subscribe(spell => containerProvider.Resolve<ISpellInfoPageService>().Open((int)spell), ThreadOption.UIThread, true);
    }
}
