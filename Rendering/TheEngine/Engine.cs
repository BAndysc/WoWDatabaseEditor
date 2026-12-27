using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using System.Threading;
using TheEngine;
using TheEngine.Resources;
using TheEngine.ECS;
using TheEngine.Input;
using TheEngine.Interfaces;
using TheEngine.Managers;
using TheEngine.Physics;
using TheEngine.Utils;
using TheEngine.Vulkan;

[assembly: InternalsVisibleTo("TheEngine.Test")]
[assembly: InternalsVisibleTo("SponzaDemo")]
[assembly: InternalsVisibleTo("TheEngineAvalonia")]
namespace TheEngine
{
    public class Engine : IDisposable
    {
        internal int GameThreadId = Environment.CurrentManagedThreadId;

        public bool IsOnGameThread => Environment.CurrentManagedThreadId == GameThreadId;

        internal Rendering.IRenderBackend Backend { get; }

        public string BackendName => Backend.Name;

        /// <summary>False when the present is paced by an external compositor (the Avalonia
        /// composition panel) - vsync is then effectively always on and <see cref="VSync"/>
        /// ignores writes.</summary>
        public bool SupportsVSyncControl => Backend.SupportsVSyncControl;

        /// <summary>Desired vsync state; applied at the start of the next frame.</summary>
        public bool VSync
        {
            get => Backend.VSync;
            set => Backend.VSync = value;
        }

        /// <summary>How the game camera and the shadow cascades are culled. Applied at the start of the next
        /// frame; switching rebuilds the GPU scene from the live entities.</summary>
        public ObjectCullingMode ObjectCulling { get; set; }

        /// <summary>True when objects are currently culled and drawn on the GPU (the result of <see cref="ObjectCulling"/>).</summary>
        public bool GpuCullingActive => renderManager.GpuCullingActive;

        /// <summary>Whether the device can cull on the GPU at all (multi-draw indirect).</summary>
        public bool GpuCullingAvailable => renderManager.GpuCullingAvailable;

        /// <summary>Whether GPU culling is the faster choice on this device (drawIndirectCount, see <see cref="ObjectCullingMode.Auto"/>).</summary>
        public bool GpuCullingRecommended => renderManager.GpuCullingRecommended;

        /// <summary>Frame-rate cap applied while <see cref="HostFocused"/> is false (0 = no cap).
        /// Saves energy when the editor window is in the background.</summary>
        public int UnfocusedFpsLimit { get; set; }

        /// <summary>Whether the hosting window is active/focused; pushed by the host (UI thread /
        /// window event loop), read by the render loop - plain bool, safe per threading policy.</summary>
        public bool HostFocused { get; set; } = true;

        private long lastUnthrottledFrameTs;

        /// <summary>Frame gate for the background fps cap: true = the caller should skip this
        /// frame (and, when it owns a dedicated render thread, sleep <paramref name="sleepMs"/> ms -
        /// capped at 50 so focus changes and teardown stay responsive). Compositor/timer-driven
        /// loops must NOT sleep (they run on the UI thread), just skip. When it returns false the
        /// frame is counted as rendered.</summary>
        public bool ShouldThrottleFrame(out int sleepMs)
        {
            sleepMs = 0;
            if (HostFocused || UnfocusedFpsLimit <= 0)
            {
                lastUnthrottledFrameTs = 0;
                return false;
            }
            long now = System.Diagnostics.Stopwatch.GetTimestamp();
            double periodMs = 1000.0 / UnfocusedFpsLimit;
            double elapsedMs = (now - lastUnthrottledFrameTs) * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
            if (lastUnthrottledFrameTs != 0 && elapsedMs < periodMs)
            {
                sleepMs = (int)Math.Min(50, periodMs - elapsedMs);
                return true;
            }
            lastUnthrottledFrameTs = now;
            return false;
        }

        internal IConfiguration Configuration { get; }

        internal ShaderManager shaderManager { get; }
        public IShaderManager ShaderManager => shaderManager;


        internal MeshManager meshManager { get; }
        public IMeshManager MeshManager => meshManager;


        internal RenderManager renderManager { get; }
        public IRenderManager RenderManager => renderManager;


        internal CameraManager cameraManger { get; }
        public ICameraManager CameraManager => cameraManger;

        internal InputManager inputManager { get; }
        public IInputManager InputManager => inputManager;

        internal LightManager lightManager { get; }
        public ILightManager LightManager => lightManager;

        internal DecalManager decalManager { get; }
        public IDecalManager DecalManager => decalManager;

        internal TextureManager textureManager { get; }
        public ITextureManager TextureManager => textureManager;

        internal MaterialManager materialManager { get; }
        public IMaterialManager MaterialManager => materialManager;

        internal PipelineManager pipelineManager { get; }
        public IPipelineManager PipelineManager => pipelineManager;

        public IWindowHost WindowHost { get; }

        internal EntityManager entityManager { get; }
        public IEntityManager EntityManager => entityManager;

        /// <summary>Memory for texts of unmanaged components</summary>
        public Utf8StringArena Strings { get; } = new();

        internal PhysicsManager physicsManager { get; }
        public IPhysicsManager PhysicsManager => physicsManager;

        internal StatsManager statsManager { get; }
        public IStatsManager StatsManager => statsManager;
        
        internal FontManager fontManager { get; }
        public IFontManager FontManager => fontManager;
        
        internal UIManager uiManager { get; }
        public IUIManager Ui => uiManager;

        internal EngineGameView gameView;
        public IEngineView GameView => gameView;

        internal EngineSceneView sceneView;
        public IEngineView SceneView => sceneView;

        public TheEngineUi EngineUi { get; }

        public EntityInspector EntityInspector;

        public double TotalTime;

        public EnterThreadPoolAwaitable EnterThreadPool;
        public EnterGameLoopAwaitable EnterGameLoop;
        public NextFrameAwaitable NextFrame;

        public long FrameCount { get; internal set; }

        internal Engine(Rendering.IRenderBackend backend, IConfiguration configuration, IWindowHost host, bool flipY)
        {
            Static.MainThreadId = Environment.CurrentManagedThreadId;
            WindowHost = host;
            //windowHost.Bind(this);

            EnterThreadPool = new EnterThreadPoolAwaitable(this);
            EnterGameLoop = new EnterGameLoopAwaitable(this);
            NextFrame = new NextFrameAwaitable(this);

            Configuration = configuration;
            Backend = backend;

            statsManager = new StatsManager();
            entityManager = new EntityManager(statsManager, this);
            physicsManager = new PhysicsManager(this);

            lightManager = new LightManager(this);
            decalManager = new DecalManager(this);
            inputManager = new InputManager(this);
            cameraManger = new CameraManager(this);

            pipelineManager = new PipelineManager(this);
            materialManager = new MaterialManager(this);
            shaderManager = new ShaderManager(this);
            meshManager = new MeshManager(this);
            textureManager = new TextureManager(this);
            renderManager = new RenderManager(this, flipY);

            gameView = new EngineGameView(this);
            sceneView = new EngineSceneView(this);

            fontManager = new FontManager(this);
            uiManager = new UIManager(this);

            EngineUi = new TheEngineUi(this);
            EntityInspector = new(this);
            AvoidLongCollections(true);
        }

        // engines which are open now, and the mode of the garbage collector from before the first one
        private static int enginesOpen;
        private static System.Runtime.GCLatencyMode latencyModeBefore;
        private static readonly object latencyModeLock = new();
        private bool closed;

        /// <summary>
        /// While a view is open the heap has gigabytes, and a full collection which stops all threads takes half a
        /// second and more: a frame which lasts that long, e.g. when flying fast over a world which loads. In this
        /// mode the full collections run next to the frames (unless the machine is short of memory).
        /// </summary>
        private static void AvoidLongCollections(bool opened)
        {
            lock (latencyModeLock)
            {
                if (opened && enginesOpen++ == 0)
                {
                    latencyModeBefore = System.Runtime.GCSettings.LatencyMode;
                    System.Runtime.GCSettings.LatencyMode = System.Runtime.GCLatencyMode.SustainedLowLatency;
                }
                else if (!opened && --enginesOpen == 0)
                    System.Runtime.GCSettings.LatencyMode = latencyModeBefore;
            }
        }
        
        internal void UpdateGui(float delta)
        {
            // todo
            meshManager.Update();
            textureManager.Update();
            materialManager.Update();
            Backend.CollectDisposedResources();
            statsManager.BufferBytes = Backend.TotalBufferBytes;
            statsManager.ReservedGpuBytes = VMASharp.Vma.ReservedBytes;

            uiManager.UpdateGui(delta);
            EntityInspector.UpdateGui(delta);
        }

        internal void Render3DGUI()
        {
            renderManager.CommandList.InsertDebugMarker("  Rendering 3D GUI");
            uiManager.Render3D();
        }

        internal void RenderGUI()
        {
            renderManager.CommandList.InsertDebugMarker("  Rendering GUI");
            uiManager.Render();
        }

        public INativeBuffer<T> CreateBuffer<T>(BufferTypeEnum bufferType, ReadOnlySpan<T> data) where T : unmanaged => Backend.CreateBuffer<T>(bufferType, data);
        public INativeBuffer<T> CreateBuffer<T>(BufferTypeEnum bufferType, int size) where T : unmanaged => Backend.CreateBuffer<T>(bufferType, size);

        /// <summary>
        /// Registers a per-frame (dynamic) global storage buffer at the given set-3 binding (must
        /// match the shader's <c>set = 3, binding = N</c>). Must be called before the first draw.
        /// The returned handle's <see cref="IGlobalBuffer{T}.BeginWrite(int)"/> is valid only during the
        /// render phase (post-BeginFrame fence wait).
        /// </summary>
        public IGlobalBuffer<T> CreateGlobalBuffer<T>(uint binding, int initialCapacity = 64) where T : unmanaged
        {
            if (Backend is not VulkanRenderBackend vk)
                throw new NotSupportedException("Global buffers require the Vulkan backend.");
            return vk.CreateGlobalBuffer<T>(binding, initialCapacity);
        }

        /// <summary>
        /// Registers a STATIC global storage buffer at the given set-3 binding (must match the
        /// shader's <c>set = 3, binding = N</c>). A single persistent backing handed out in
        /// fixed-size slots, written only when contents change (e.g. terrain tile load/unload)
        /// rather than per frame. See <see cref="IStaticGlobalBuffer{T}"/>.
        /// </summary>
        public IStaticGlobalBuffer<T> CreateStaticGlobalBuffer<T>(uint binding, int slotElementCount, int initialSlots = 8) where T : unmanaged
        {
            if (Backend is not VulkanRenderBackend vk)
                throw new NotSupportedException("Global buffers require the Vulkan backend.");
            return vk.CreateStaticGlobalBuffer<T>(binding, slotElementCount, initialSlots);
        }

        /// <summary>
        /// To call when an engine is gone and nothing holds it any more. All that it had loaded (gigabytes, with a
        /// game on it) is garbage then, but stays in the memory of the process until the runtime happens to collect:
        /// with the view closed little is allocated, so that can be never.
        /// </summary>
        public static void CollectWhatIsLeft()
        {
            Collect();
            // Who calls this still holds the engine while it does (the panel which closes, the document of the view):
            // most of what was loaded is free only when they have let go, a moment later. Without the second time
            // half a gigabyte and more stayed until the runtime collected by itself.
            System.Threading.Tasks.Task.Delay(TimeSpan.FromSeconds(1))
                .ContinueWith(static _ => Collect(), System.Threading.Tasks.TaskScheduler.Default);
        }

        private static void Collect()
        {
            System.Runtime.GCSettings.LargeObjectHeapCompactionMode = System.Runtime.GCLargeObjectHeapCompactionMode.CompactOnce;
            GC.Collect();
            // what had a finalizer (textures, meshes, materials) is free only after it ran
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }

        public void Dispose()
        {
            if (!closed)
            {
                closed = true;
                AvoidLongCollections(false);
            }
            uiManager.Dispose();
            fontManager.Dispose();
            lightManager.Dispose();
            decalManager.Dispose();
            cameraManger.Dispose();
            materialManager.Dispose();
            renderManager.Dispose();
            meshManager.Dispose();
            textureManager.Dispose();
            shaderManager.Dispose();
            entityManager.Dispose();
            Strings.Dispose();
            backgroundThreads.Dispose();
            physicsManager.Dispose();
            Backend.Dispose();
        }

        internal readonly BackgroundThreads backgroundThreads = new();
        private List<Action>[] nextFrameActions = [new List<Action>(), new List<Action>()];
        private int currentNextFrameActionsIndex = 0;
        private ConcurrentQueue<Action> multithreadedActions = new ConcurrentQueue<Action>();

        internal void ExecuteNextFrameActions()
        {
            var previousActions = nextFrameActions[currentNextFrameActionsIndex];
            currentNextFrameActionsIndex = 1 - currentNextFrameActionsIndex;
            if (previousActions.Count > 0)
            {
                for (var index = 0; index < previousActions.Count; index++)
                {
                    var action = previousActions[index];
                    action();
                }

                previousActions.Clear();
            }

            // what other threads handed over runs for a part of the frame only: the rest waits for the next one
            // (see TheEngineSynchronizationContext.FrameBudgetMs)
            long start = System.Diagnostics.Stopwatch.GetTimestamp();
            while (multithreadedActions.TryDequeue(out var action))
            {
                action();
                if (System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds >= TheEngineSynchronizationContext.FrameBudgetMs)
                    break;
            }
        }

        internal void PostNextFrame(Action continuation)
        {
            if (Environment.CurrentManagedThreadId == GameThreadId)
            {
                nextFrameActions[currentNextFrameActionsIndex].Add(continuation);
            }
            else
            {
                multithreadedActions.Enqueue(continuation);
            }
        }

        public void BeginFrame()
        {
            InFrame = true;
            Backend.BeginFrame();
        }

        public void EndFrame()
        {
            Backend.EndFrame();
            InFrame = false;
        }

        public bool InFrame { get; private set; }
    }

    public class EnterGameLoopAwaitable
    {
        private readonly Engine engine;

        public Awaiter GetAwaiter() => new Awaiter(engine);

        public EnterGameLoopAwaitable(Engine engine)
        {
            this.engine = engine;
        }

        public struct Awaiter(Engine engine) : System.Runtime.CompilerServices.INotifyCompletion
        {
            public bool IsCompleted => false;

            public void OnCompleted(Action continuation)
            {
                if (Environment.CurrentManagedThreadId == engine.GameThreadId)
                {
                    if (!engine.Backend.InFrame)
                    {
                        throw new Exception("will crash!");
                    }
                    continuation();
                }
                else
                    engine.PostNextFrame(continuation);
            }

            public void GetResult() { }
        }
    }
    public class EnterThreadPoolAwaitable
    {
        private readonly Engine engine;

        public EnterThreadPoolAwaitable(Engine engine)
        {
            this.engine = engine;
        }

        public Awaiter GetAwaiter() => new Awaiter(engine);

        public struct Awaiter(Engine engine) : System.Runtime.CompilerServices.INotifyCompletion
        {
            public bool IsCompleted => false;

            public void OnCompleted(Action continuation)
            {
                if (BackgroundThreads.IsCurrent)
                    continuation();
                else
                    engine.backgroundThreads.Post(continuation);
            }

            public void GetResult() { }
        }
    }

    public class NextFrameAwaitable
    {
        private readonly Engine engine;

        public NextFrameAwaitable(Engine engine)
        {
            this.engine = engine;
        }

        public Awaiter GetAwaiter() => new Awaiter(engine);

        public struct Awaiter(Engine engine) : System.Runtime.CompilerServices.INotifyCompletion
        {
            public bool IsCompleted => false;

            public void OnCompleted(Action continuation)
            {
                engine.PostNextFrame(continuation);
            }

            public void GetResult() { }
        }
    }

}
