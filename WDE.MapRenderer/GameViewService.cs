using Avalonia.Controls;
using Prism.Ioc;
using WDE.Common.Disposables;
using WDE.Common.Managers;
using WDE.Common.MPQ;
using WDE.Common.Services;
using WDE.Common.Services.MessageBox;
using WDE.Common.Tasks;
using WDE.Common.Utils;
using WDE.Module.Attributes;

namespace WDE.MapRenderer
{
    [AutoRegister]
    [SingleInstance]
    public class GameViewService : IGameView, IGameViewService
    {
        private readonly Lazy<IDocumentManager> documentManager;
        private readonly IMessageBoxService messageBoxService;
        private readonly IContainerProvider provider;
        private readonly Lazy<IMpqService> mpqService;
        private readonly Lazy<IConfigureService> configureService;
        // mutated on the UI thread, but Modules is enumerated by ModuleManager's ctor on the game thread
        private readonly object modulesLock = new();
        private List<Func<IContainerProvider, IGameModule>> modules = new();

        public IEnumerable<Func<IContainerProvider, IGameModule>> Modules
        {
            get
            {
                lock (modulesLock)
                    return modules.ToArray();
            }
        }
        public event Action<Func<IContainerProvider, IGameModule>>? ModuleRegistered;
        public event Action<Func<IContainerProvider, IGameModule>>? ModuleRemoved;

        public GameViewService(Lazy<IDocumentManager> documentManager,
            IMessageBoxService messageBoxService,
            IContainerProvider provider,
            Lazy<IMpqService> mpqService,
            Lazy<IConfigureService> configureService)
        {
            this.documentManager = documentManager;
            this.messageBoxService = messageBoxService;
            this.provider = provider;
            this.mpqService = mpqService;
            this.configureService = configureService;
        }
        
        public IDisposable RegisterGameModule(Func<IContainerProvider, IGameModule> gameModule)
        {
            lock (modulesLock)
                modules.Add(gameModule);
            ModuleRegistered?.Invoke(gameModule);
            return new ActionDisposable(() =>
            {
                lock (modulesLock)
                {
                    var indexOf = modules.IndexOf(gameModule);
                    modules[indexOf] = modules[^1];
                    modules.RemoveAt(modules.Count - 1);
                }
                ModuleRemoved?.Invoke(gameModule);
            });
        }

        public bool IsSupported => true;

        public async Task<Game?> Open()
        {
            if (!GlobalApplication.Supports3D)
            {
                await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                    .SetTitle("Can't load game view")
                    .SetMainInstruction("Can't load the game view")
                    .SetContent("Unfortunately the 3D view is not supported on your platform (Linux, right?) ")
                    .WithOkButton(false)
                    .Build());
                return null;
            }
            var existing = documentManager.Value.TryFindDocumentEditor<GameViewModel>(x => true);
            if (existing == null)
            {
                if (!mpqService.Value.IsConfigured())
                {
                    await TellOfMissingClient();
                    return null;
                }
                existing = provider.Resolve<GameViewModel>();
                documentManager.Value.OpenDocument(existing);
            }
            else
                documentManager.Value.ActiveDocument = existing;
            return existing.CurrentGame;
        }

        private async Task TellOfMissingClient()
        {
            if (await messageBoxService.ShowDialog(new MessageBoxFactory<bool>()
                    .SetTitle("Missing settings")
                    .SetMainInstruction("Missing WoW folder configuration")
                    .SetContent("The 3D view reads the maps and models from the game client, and its folder is not set or doesn't exist. Set the folder of your WoW client in the settings -> 3D world renderer.")
                    .WithButton("Open settings", true, isDefault: true)
                    .WithButton("Cancel", false, isCancel: true)
                    .Build()))
                configureService.Value.ShowSettings<WorldRendererSettingsViewModel>();
        }

        void IGameViewService.Open()
        {
            Open().ListenErrors();
        }
    }
}