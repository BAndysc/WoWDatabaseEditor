using System.Runtime.InteropServices;
using TheEngine;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Interfaces;
using TheEngine.PhysicsSystem;
using TheEngine.Rendering;
using TheEngine.Resources;
using TheEngine.Utils;
using TheMaths;
using Veldrid;
using WDE.MapRenderer.Managers.Entities;
using WDE.MpqReader.DBC;

namespace WDE.MapRenderer.Managers.Weather;

/// <summary>
/// Rain, snow and sandstorms around the camera, and the light of a storm. All the drops are made by the shader from
/// their numbers: they fill a box which goes with the camera, while each of them stays where it is in the world.
/// </summary>
public sealed class WeatherSystem : IRenderStage
{
    // from a clear sky to the strongest storm
    private const float ChangeMs = 12_000;
    private const float MinAmount = 0.005f;
    private const int CoverLookupsInFrame = 4;
    private const float CoverSearchHeight = 400;
    private static readonly Vector3 SandColor = new(0.86f, 0.7f, 0.5f);
    private static readonly Vector2 UsualWind = new(1.4f, 0.6f);

    /// <summary>Must match weather.vert</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct Layer
    {
        public Vector4 Box; // w: how much it sways
        public Vector4 Offset; // w: the kind of the picture: 0 streak, 1 flake, 2 mist
        public Vector4 Velocity; // w: how long a streak is
        public Vector4 Color;
        public Vector4 Look; // x: width, y: how far it is seen from (part of the box), z: how much the light counts, w: seed
    }

    private struct LayerState
    {
        public Layer Data;
        public int Count;
    }

    private readonly Engine engine;
    private readonly IEntityManager entityManager;
    private readonly LightingManager lightingManager;
    private readonly CameraManager cameraManager;
    private readonly RaycastSystem raycastSystem;
    private readonly IGameContext gameContext;
    private readonly WeatherCover cover = new();
    private readonly Func<float, float, float?> findTop;
    private readonly Entity entity;
    private readonly LayerState[] layers = new LayerState[2];
    private int layersCount;
    private float searchFrom;
    private int coverOfMap = -1;
    private Material? material;
    private IMesh? dummyMesh;
    private float swayTime;

    // what the weather should be
    private WeatherKind toldKind;
    private float toldAmount;
    private Vector3 toldColor = Vector3.One;
    private float toldStormLight = 1;
    private bool toldAtOnce;

    public string Name => "Weather";
    public RenderPoint RenderPoints => RenderPoint.Transparent;

    /// <summary>The weather which the user wants to see, whatever is told by others. Null = as it is told.</summary>
    public WeatherKind? ManualKind { get; set; }
    public float ManualAmount { get; set; } = 0.7f;

    public WeatherSystem(Engine engine, IGameContext gameContext, IEntityManager entityManager, LightingManager lightingManager,
        CameraManager cameraManager, RaycastSystem raycastSystem, Archetypes archetypes, EntityInspector entityInspector)
    {
        this.engine = engine;
        this.gameContext = gameContext;
        this.entityManager = entityManager;
        this.lightingManager = lightingManager;
        this.cameraManager = cameraManager;
        this.raycastSystem = raycastSystem;
        findTop = FindTop;
        entity = entityManager.CreateEntity(archetypes.WeatherArchetype, "Weather");
        entityManager.GetComponent<Weather>(entity) = new Weather { Color = Vector3.One, Wind = UsualWind };
        entityInspector.RegisterInspectorDrawer(new WeatherInspector());
        engine.RenderManager.RegisterRenderStage(this);
    }

    /// <summary>What the weather is, told every frame or only when it changes.</summary>
    /// <param name="weather">null = the sky is clear</param>
    /// <param name="amount">0 - 1</param>
    /// <param name="atOnce">false = the change takes a while</param>
    public void Tell(DbcWeather? weather, float amount, bool atOnce)
    {
        toldKind = weather?.Kind ?? WeatherKind.None;
        toldAmount = toldKind == WeatherKind.None ? 0 : Math.Clamp(amount, 0, 1);
        toldColor = weather?.Color ?? Vector3.One;
        toldStormLight = weather?.StormLight ?? 0;
        toldAtOnce = atOnce;
    }

    public void Update(float delta)
    {
        ref var weather = ref entityManager.GetComponent<Weather>(entity);
        if (ManualKind is { } manual)
            Change(ref weather, manual, manual == WeatherKind.None ? 0 : ManualAmount, Vector3.One, 1, true, delta);
        else
            Change(ref weather, toldKind, toldAmount, toldColor, toldStormLight, toldAtOnce, delta);

        // a drizzle doesn't darken the sky yet
        float storm = weather.Kind == WeatherKind.Particles ? 0 : Math.Clamp((weather.Amount - 0.1f) / 0.6f, 0, 1);
        lightingManager.StormWeight = storm * weather.StormLight;
        lightingManager.Dust = weather.Kind == WeatherKind.Sand ? weather.Amount : 0;
        lightingManager.DustColor = weather.Color * SandColor;

        layersCount = 0;
        if (weather.Amount < MinAmount || weather.Kind == WeatherKind.None || !lightingManager.CurrentLight.HasLight)
            return;

        if (coverOfMap != gameContext.CurrentMapId)
        {
            coverOfMap = gameContext.CurrentMapId;
            cover.Clear();
        }
        var eye = cameraManager.Position;
        searchFrom = eye.Z + CoverSearchHeight;
        cover.Update(eye, CoverLookupsInFrame, findTop);

        float seconds = Math.Min(delta, 100) / 1000;
        swayTime = (swayTime + seconds) % 1000;
        SetLayers(in weather, seconds);
    }

    private static void Change(ref Weather weather, WeatherKind kind, float amount, Vector3 color, float stormLight, bool atOnce, float delta)
    {
        // one kind goes away before the next one comes
        bool isOther = weather.Kind != kind && weather.Kind != WeatherKind.None && !atOnce;
        float target = isOther ? 0 : amount;
        float step = atOnce ? 1 : delta / ChangeMs;
        weather.Amount = target > weather.Amount ? Math.Min(target, weather.Amount + step) : Math.Max(target, weather.Amount - step);
        if (isOther && weather.Amount > 0 || kind == WeatherKind.None && weather.Amount > 0)
            return;
        weather.Kind = kind;
        weather.Color = color;
        weather.StormLight = stormLight;
    }

    private float? FindTop(float x, float y) =>
        raycastSystem.Raycast(new Ray(new Vector3(x, y, searchFrom), Vectors.Down), null, false, Collisions.COLLISION_MASK_STATIC)?.Item2.Z;

    private void SetLayers(in Weather weather, float seconds)
    {
        var color = weather.Color;
        var wind = weather.Wind;
        switch (weather.Kind)
        {
            case WeatherKind.Rain:
                Add(seconds, 18_000 * weather.Amount, new Vector3(50, 50, 30), 0, 0, new Vector3(wind * 2, -24), 1.2f,
                    new Vector4(color * new Vector3(0.8f, 0.87f, 0.96f), 0.6f), 0.02f, 0.7f);
                break;
            case WeatherKind.Snow:
                Add(seconds, 26_000 * weather.Amount, new Vector3(44, 44, 26), 0.35f, 1, new Vector3(wind, -1.9f), 0,
                    new Vector4(color, 1), 0.06f, 0.6f);
                break;
            case WeatherKind.Sand:
                var sand = color * SandColor;
                Add(seconds, 700 * weather.Amount, new Vector3(56, 56, 18), 0, 2, new Vector3(wind * 7, -0.2f), 0,
                    new Vector4(sand, 0.3f), 6, 0.8f);
                Add(seconds, 16_000 * weather.Amount, new Vector3(40, 40, 16), 0.1f, 0, new Vector3(wind * 11, -0.8f), 0.3f,
                    new Vector4(sand, 0.8f), 0.02f, 0.6f);
                break;
            case WeatherKind.Particles:
                Add(seconds, 900 * weather.Amount, new Vector3(50, 50, 24), 0.8f, 1, new Vector3(wind * 0.5f, -0.6f), 0,
                    new Vector4(color, 0.8f), 0.04f, 0.3f);
                break;
        }
    }

    private void Add(float seconds, float count, Vector3 box, float sway, int picture, Vector3 velocity, float length, Vector4 color, float width, float lit)
    {
        ref var layer = ref layers[layersCount];
        // how far they have come already is kept: another wind only turns them, they don't jump
        var offset = layer.Data.Offset.XYZ() + velocity * seconds;
        layer.Data = new Layer
        {
            Box = new Vector4(box, sway),
            Offset = new Vector4(offset.X % box.X, offset.Y % box.Y, offset.Z % box.Z, picture),
            Velocity = new Vector4(velocity, length),
            Color = color,
            Look = new Vector4(width, swayTime, lit, layersCount)
        };
        layer.Count = (int)count;
        layersCount++;
    }

    public void PrepareFrame(ICamera camera)
    {
    }

    public void Render(RenderPoint point, EngineCommandList commandList, ICamera camera)
    {
        if (layersCount == 0 || lightingManager.IsUnderWater)
            return;
        dummyMesh ??= engine.MeshManager.CreateMesh(new Vector3[2], Array.Empty<ushort>());
        material ??= CreateMaterial();
        commandList.SetBuffer("WeatherCover", commandList.UploadTransientBuffer(MemoryMarshal.Cast<float, Vector4>(cover.Heights)));
        for (int i = 0; i < layersCount; ++i)
        {
            if (layers[i].Count == 0)
                continue;
            commandList.SetBuffer("WeatherLayer", commandList.UploadTransientBuffer((ReadOnlySpan<Layer>)new ReadOnlySpan<Layer>(in layers[i].Data)));
            commandList.SetMaterial(material, ShaderPassType.Forward);
            commandList.Draw(dummyMesh, layers[i].Count * 6);
        }
    }

    private Material CreateMaterial()
    {
        var blending = new BlendAttachmentDescription
        {
            BlendEnabled = true,
            ColorFunction = BlendFunction.Add,
            AlphaFunction = BlendFunction.Add,
            SourceColorFactor = BlendFactor.SourceAlpha,
            DestinationColorFactor = BlendFactor.InverseSourceAlpha,
            // the alpha of the view stays as it is (the view is composited with alpha blending)
            SourceAlphaFactor = BlendFactor.Zero,
            DestinationAlphaFactor = BlendFactor.One
        };
        var pipeline = engine.PipelineManager.CreatePipeline(engine.ShaderManager.LoadShader("data/weather.json"), PrimitiveTopology.TriangleList,
            new GraphicsPipelineDescription
            {
                BlendState = new BlendStateDescription { AttachmentStates = new[] { blending } },
                RasterizerState = RasterizerStateDescription.CullNone,
                DepthStencilState = new DepthStencilStateDescription(true, false, ComparisonKind.LessEqual)
            }, false);
        return engine.MaterialManager.CreateMaterial(pipeline);
    }

    public void EndFrame()
    {
    }

    public void Dispose()
    {
        engine.RenderManager.UnregisterRenderStage(this);
        entityManager.DestroyEntity(entity);
        if (dummyMesh != null)
        {
            engine.MeshManager.DisposeMesh(dummyMesh);
            dummyMesh = null;
        }
    }
}
