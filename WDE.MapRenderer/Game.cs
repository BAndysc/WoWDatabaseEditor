using System.Windows.Input;
using Prism.Ioc;
using TheEngine;
using TheEngine.Coroutines;
using TheEngine.ECS;
using TheEngine.Interfaces;
using TheEngine.PhysicsSystem;
using TheEngine.Utils;
using Unity;
using WDE.Common.Database;
using WDE.Common.DBC;
using WDE.Common.MPQ;
using WDE.Common.Services.MessageBox;
using WDE.Common.Tasks;
using WDE.Common.Utils;
using WDE.MapRenderer.Managers;
using WDE.Module;
using WDE.Module.Attributes;

namespace WDE.MapRenderer;

[AutoRegister]
public class Game : IGame
{
    private readonly IMpqService mpqService;
    private readonly IGameView gameView;
    private readonly IGameProperties gameProperties;
    private readonly IMessageBoxService messageBoxService;
    private readonly IMainThread mainThread;
    private readonly IDatabaseClientFileOpener databaseClientFileOpener;
    private readonly IDatabaseProvider databaseProvider;
    private readonly IScopedContainer scopedContainer;
    private readonly IEnumerable<IGameScopeRegistrar> scopeRegistrars;
    private GameManager? manager;
    public GameManager? Manager => manager; 
        
    private readonly TaskCompletionSource<bool> waitForInitialized = new(TaskCreationOptions.RunContinuationsAsynchronously);
    /// <summary>false = it failed, or was closed before it started</summary>
    public Task<bool> WaitForInitialized => waitForInitialized.Task;
    public event Action? OnInitialized;
    public event Action? OnFailedInitialize;
    /// <summary>null = not started, or gone</summary>
    private IScopedContainer? gameScope;
    
    public Game(IMpqService mpqService, 
        IGameView gameView,
        IGameProperties gameProperties,
        IMessageBoxService messageBoxService,
        IMainThread mainThread,
        IDatabaseClientFileOpener databaseClientFileOpener,
        IDatabaseProvider databaseProvider,
        IScopedContainer scopedContainer,
        IEnumerable<IGameScopeRegistrar> scopeRegistrars)
    {
        this.mpqService = mpqService;
        this.gameView = gameView;
        this.gameProperties = gameProperties;
        this.messageBoxService = messageBoxService;
        this.mainThread = mainThread;
        this.databaseClientFileOpener = databaseClientFileOpener;
        this.databaseProvider = databaseProvider;
        this.scopedContainer = scopedContainer;
        this.scopeRegistrars = scopeRegistrars;
    }

    public bool Initialize(Engine engine)
    {
        gameScope = scopedContainer.CreateScope();
        var provider = gameScope;
        var registry = gameScope;

        registry.RegisterInstance(typeof(IGameProperties), gameProperties);
        registry.RegisterInstance(typeof(Engine), engine);
        registry.RegisterInstance(typeof(IUIManager), engine.Ui);
        registry.RegisterInstance(typeof(ICameraManager), engine.CameraManager);
        registry.RegisterInstance(typeof(IEntityManager), engine.EntityManager);
        registry.RegisterInstance(typeof(IFontManager), engine.FontManager);
        registry.RegisterInstance(typeof(IInputManager), engine.InputManager);
        registry.RegisterInstance(typeof(ILightManager), engine.LightManager);
        registry.RegisterInstance(typeof(EntityInspector), engine.EntityInspector);
        registry.RegisterInstance(typeof(IMaterialManager), engine.MaterialManager);
        registry.RegisterInstance(typeof(IMeshManager), engine.MeshManager);
        registry.RegisterInstance(typeof(IRenderManager), engine.RenderManager);
        registry.RegisterInstance(typeof(IPipelineManager), engine.PipelineManager);
        registry.RegisterInstance(typeof(IShaderManager), engine.ShaderManager);
        registry.RegisterInstance(typeof(IStatsManager), engine.StatsManager);
        registry.RegisterInstance(typeof(ITextureManager), engine.TextureManager);
        registry.RegisterInstance(typeof(IContainerProvider), provider);
        registry.RegisterInstance(typeof(IContainerRegistry), registry);
        registry.RegisterInstance(typeof(IMpqService), mpqService);
        registry.RegisterInstance(typeof(IGameView), gameView);
        registry.RegisterInstance(typeof(IMessageBoxService), messageBoxService);
        registry.RegisterInstance(typeof(IDatabaseClientFileOpener), databaseClientFileOpener);
        registry.RegisterInstance(typeof(IDatabaseProvider), databaseProvider);
            
        registry.RegisterSingleton<NotificationsCenter>();
        registry.RegisterSingleton<TimeManager>();
        registry.RegisterSingleton<ScreenSpaceSelector>();
        registry.RegisterSingleton<DbcManager>();
        registry.RegisterSingleton<LoadingManager>();
        registry.RegisterSingleton<LoadBudget>();
        registry.RegisterSingleton<WoWTextureManager>();
        registry.RegisterSingleton<WoWMeshManager>();
        registry.RegisterSingleton<MdxManager>();
        // AnimationSystem owns the engine-global m2 bone/color/texTransform buffers (set-3 bindings
        // 0/1/2) and per-frame allocation state, so it must be a single shared instance - both
        // GameManager and SpawnViewer depend on it, and two instances would double-register those
        // bindings (and double-write the buffers).
        registry.RegisterSingleton<AnimationSystem>();
        registry.RegisterSingleton<WmoManager>();
        registry.RegisterSingleton<WorldManager>();
        registry.RegisterSingleton<LowDetailHeightMapManager>();
        registry.RegisterSingleton<ZoneAreaManager>();
        registry.RegisterSingleton<ChunkManager>();
        registry.RegisterSingleton<CameraManager>();
        registry.RegisterSingleton<LightingManager>();
        registry.RegisterSingleton<Managers.Sky.SkyManager>();
        registry.RegisterSingleton<Managers.Weather.WeatherSystem>();
        registry.RegisterSingleton<Managers.Clutter.GroundClutterSystem>();
        registry.RegisterSingleton<AreaTriggerManager>();
        registry.RegisterSingleton<StatusIconsManager>();
        registry.RegisterSingleton<Modules.WorldMapLayers>();
        registry.RegisterSingleton<Managers.Effects.M2EffectsManager>();
        registry.RegisterSingleton<Managers.Effects.SpellVisualManager>();
        registry.RegisterSingleton<Managers.Effects.SpellAreaSystem>();
        registry.RegisterSingleton<Managers.Effects.GroundPictureSystem>();
        registry.RegisterSingleton<RaycastSystem>();
        registry.RegisterSingleton<ModuleManager>();
        registry.RegisterSingleton<CoroutineManager>();
        registry.RegisterSingleton<IGameFiles, GameFiles>();
        registry.RegisterSingleton<IChangesManager, ChangesManager>();
        registry.RegisterSingleton<IWorldInteractionService, WorldInteractionService>();

        // other modules' 3D-only services (the spawn editors etc.) go into the game scope here,
        // so they live and die with this game session instead of the global container
        foreach (var registrar in scopeRegistrars)
            registrar.RegisterScopedTypes(registry);

        manager = (GameManager)provider.Resolve(typeof(GameManager));
        registry.RegisterInstance<IGameContext>(manager);

        bool success;
        try
        {
            success = manager.Initialize();
        }
        catch (Exception e)
        {
            Console.WriteLine(e);
            var details = $"Details: {e.GetBaseException().Message}\n\nPlease report to the developer.";
            // Initialize runs on the game thread, dialogs must be created on the UI thread
            mainThread.Dispatch(() => messageBoxService.SimpleDialog("Error", "Couldn't initialize the 3D view", details).ListenErrors());
            success = false;
        }
        if (!success)
        {
            manager.DisposeGame();
            manager = null;
            OnFailedInitialize?.Invoke();
            waitForInitialized.TrySetResult(false);
            return false;
        }

        OnInitialized?.Invoke();
        waitForInitialized.TrySetResult(true);

        return success;
    }

    public void Update(float diff)
    {
        manager?.Update(diff);
    }

    public void Render(float delta)
    {
        manager?.Render(delta);
    }

    public void RenderTransparent(float delta)
    {
        manager?.RenderTransparent(delta);
    }

    public void RenderGUI(float delta)
    {
        manager?.RenderGui(delta);
    }

    public event Action? RequestDispose;
    public event Action<Game>? OnAfterDisposed;
        
    public void DoDispose()
    {
        if (RequestDispose is { } request)
            request();
        else
            DisposeGame(); // no panel shows it (yet)
    }
        
    public void DisposeGame()
    {
        try
        {
            manager?.DisposeGame();
            gameScope?.Dispose();
        }

        finally
        {
            // whoever still holds this object (a binding, a view model for a moment longer) must not hold through
            // it all that the view had loaded: the manager, and the container with everything which was made in it
            manager = null;
            gameScope = null;
            // also when the end itself fails (after a frame which failed): the document waits for this to close
            OnAfterDisposed?.Invoke(this);
            waitForInitialized.TrySetResult(false);
        }
    }

    /// <summary>The view can't go on (told on the UI thread): the one who shows it closes it.</summary>
    public event Action? OnFailed;

    public void FrameFailed(Exception exception)
    {
        var details = "The view was closed, the rest of the editor is not touched. It can be opened again.\n\n" +
                      $"Details: {exception.GetType().Name}: {exception.Message}\n\nPlease report to the developer.";
        // this is the game thread, dialogs must be created on the UI thread
        mainThread.Dispatch(() =>
        {
            messageBoxService.SimpleDialog("Error", "The 3D view stopped because of an error", details).ListenErrors();
            OnFailed?.Invoke();
        });
    }

    public T? Resolve<T>() where T : class
    {
        return manager?.ResolveInstance<T>();
    }

    public List<(string, ICommand, object?)>? GenerateContextMenu()
    {
        return manager?.GenerateContextMenu();
    }
}