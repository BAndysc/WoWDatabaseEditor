using System.Runtime.InteropServices;
using TheEngine.Resources;
using TheEngine.Components;
using TheEngine.Data;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Handles;
using TheEngine.Interfaces;
using TheMaths;
using Veldrid;
using WDE.MapRenderer.StaticData;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers
{
    public class AnimatedM2Light : IManagedComponentData
    {
        public M2 M2 { get; set; }
        public M2Light M2Light { get; set; }
        public float _time;
    }

    public class LightingManager
    {
        private readonly IGameContext gameContext;
        private readonly IGameProperties gameProperties;
        private readonly CameraManager cameraManager;
        private readonly LightStore lightStore;
        private readonly ILightManager lightManager;
        private readonly TimeManager timeManager;
        private readonly IEntityManager entityManager;
        // sun (primary, shadow-casting) and moon (secondary) directional lights, now ECS entities
        // whose direction is their LocalToWorld forward (driven each frame from the day/night cycle).
        private Entity sunEntity;
        private Entity moonEntity;
        private Entity shadowConfigEntity;
        private Entity ambientOcclusionEntity;
        private Entity antiAliasingEntity;
        private Entity hdrEntity;
        private readonly List<DbcLight> mapLights = new();
        private int? mapLightsOf;
        // the outlines of the map with lights of their own, and the light of each
        private readonly List<ZoneLight> zones = new();
        private readonly List<DbcLight> zoneLights = new();

        public LightingManager(IGameContext gameContext,
            IGameProperties gameProperties,
            CameraManager cameraManager,
            LightStore lightStore,
            ILightManager lightManager,
            TimeManager timeManager,
            IEntityManager entityManager)
        {
            this.gameContext = gameContext;
            this.gameProperties = gameProperties;
            this.cameraManager = cameraManager;
            this.lightStore = lightStore;
            this.lightManager = lightManager;
            this.timeManager = timeManager;
            this.entityManager = entityManager;
        }

        /// <summary>Light at the camera now</summary>
        public BlendedLight CurrentLight { get; } = new();
        /// <summary>How much of the light of a storm there is, 0 - 1 (set by the weather)</summary>
        public float StormWeight { get; set; }
        /// <summary>How much dust there is in the air, 0 - 1: it hides what is far away</summary>
        public float Dust { get; set; }
        public Vector3 DustColor { get; set; }
        public bool IsUnderWater { get; private set; }
        // how far below the top of the water the eye is under it, and how far it sees there
        private const float UnderwaterMargin = 0.2f;
        private const float UnderwaterSight = 110;
        private const float DustSight = 160;
        private const float DustDensity = 0.012f;

        private const uint DefaultLightId = 1;

        // the density of the fog in the tables is in these
        private const float DensityPerYard = 0.0005f;

        private static bool HasLightWithParams(List<DbcLight> lights)
        {
            foreach (var light in lights)
            {
                if (light.LightParams[0] != null)
                    return true;
            }
            return false;
        }

        private float cachedDelta;

        public void Update(float delta)
        {
            cachedDelta = delta;
            if (mapLightsOf != gameContext.CurrentMapId)
            {
                mapLightsOf = gameContext.CurrentMapId;
                mapLights.Clear();
                foreach (var light in lightStore)
                {
                    if (light.Continent == mapLightsOf)
                        mapLights.Add(light);
                }
                // a map without lights of its own (many dungeons) has the first light of the game, as in the client:
                // without it the map kept the light of the map which was open before and had no sky at all
                if (!HasLightWithParams(mapLights) && lightStore.TryGetValue(DefaultLightId, out var defaultLight))
                    mapLights.Add(defaultLight);
                zones.Clear();
                zoneLights.Clear();
                foreach (var zone in gameContext.DbcManager.ZoneLightStore.GetZones(mapLightsOf.Value))
                {
                    if (!lightStore.TryGetValue(zone.LightId, out var zoneLight) || zoneLight.LightParams[0] == null)
                        continue;
                    zones.Add(zone);
                    zoneLights.Add(zoneLight);
                }
            }
            CurrentLight.Calculate(mapLights, cameraManager.Position, timeManager.Time, zones, zoneLights, StormWeight);

            EnsureDirectionalLights();
            // the toggle only flips Disabled, so the rest of the (inspector-editable) shadow
            // settings survive turning shadows off and on
            entityManager.GetComponent<CascadeShadowMap>(shadowConfigEntity).Disabled = gameProperties.DisableShadows;
            entityManager.GetComponent<AmbientOcclusion>(ambientOcclusionEntity).Enabled = !gameProperties.DisableAmbientOcclusion;
            entityManager.GetComponent<AntiAliasing>(antiAliasingEntity).Enabled = !gameProperties.DisableAntiAliasing;
            entityManager.GetComponent<Bloom>(hdrEntity).Enabled = !gameProperties.DisableHdr;
            entityManager.GetComponent<ToneMapping>(hdrEntity).Enabled = !gameProperties.DisableHdr;
            ref var sunLight = ref entityManager.GetComponent<Light>(sunEntity);
            ref var moonLight = ref entityManager.GetComponent<Light>(moonEntity);

            if (gameProperties.OverrideLighting)
            {
                sunLight.Color = Vector4.One;
                sunLight.AmbientColor = new Vector4(1, 1, 1, 0.4f);

                moonLight.Color = Vector4.One;
            }
            else if (CurrentLight.HasLight)
            {
                var lightColor = CurrentLight.GetColor(LightIntParamType.GeneralLightning);
                var ambientLight = CurrentLight.GetColor(LightIntParamType.AmbientLight);

                sunLight.Color = lightColor;
                sunLight.AmbientColor = ambientLight;

                moonLight.Color = lightColor;

                // fog is now a per-camera property; drive the game view camera's fog from the sky.
                var fogEnd = Math.Max(CurrentLight.GetFloat(LightFloatParamType.FogDistance) / 36, 1000);
                var mult = Math.Max(CurrentLight.GetFloat(LightFloatParamType.FogMultiplier), 0.5f);
                var eye = cameraManager.Position;
                IsUnderWater = gameContext.ChunkManager.LiquidLevelOver(eye) is { } level && eye.Z < level - UnderwaterMargin;
                if (IsUnderWater)
                {
                    // under water nobody sees far, and all is of its color
                    gameContext.Engine.CameraManager.MainCamera.Fog = new FogSettings()
                    {
                        Enabled = true,
                        Color = CurrentLight.GetColor(LightIntParamType.OceanDeep),
                        End = UnderwaterSight,
                        Start = 0,
                    };
                }
                else
                {
                    var fog = new FogSettings()
                    {
                        Enabled = true,
                        Color = CurrentLight.GetColor(LightIntParamType.FogInTheBackground),
                        End = fogEnd,
                        Start = fogEnd * mult,
                        Density = CurrentLight.GetFloat(LightFloatParamType.FogDensity) * DensityPerYard,
                        HeightDensity = CurrentLight.GetFloat(LightFloatParamType.FogHeightDensity) * DensityPerYard,
                        Height = CurrentLight.GetFloat(LightFloatParamType.FogHeight),
                        HeightScale = CurrentLight.GetFloat(LightFloatParamType.FogHeightScaler),
                        HeightColor = CurrentLight.GetColor(LightIntParamType.HeightFog),
                        EndColor = CurrentLight.GetColor(LightIntParamType.EndFog),
                        EndColorDistance = CurrentLight.GetFloat(LightFloatParamType.EndFogColorDistance),
                    };
                    if (Dust > 0)
                        AddDust(ref fog);
                    gameContext.Engine.CameraManager.MainCamera.Fog = fog;
                }
            }

            // also when the light above is not the one of the map, then the fog stays as it was; it has no end before the first one
            var shownFog = gameContext.Engine.CameraManager.MainCamera.Fog;
            shownFog.Enabled = !gameProperties.DisableFog && shownFog.End > 0;
            gameContext.Engine.CameraManager.MainCamera.Fog = shownFog;

            float timeOfDay = (timeManager.Time.TotalMinutes + timeManager.MinuteFraction) / 1440.0f;
            float angle = (timeOfDay - 8 / 24.0f) * (float)Math.PI * 2;
            var sin = (float)Math.Sin(angle);
            var cos = (float)Math.Cos(angle);
            Vector3 sunPosition = new Vector3(0, -cos, sin);//sin * 30);//sin * 20, cos * 10, cos * 20);
            var sunForward = Vectors.Normalize(Vector3.Zero - sunPosition);
            var moonForward = -sunForward;

            // keep type/shadow flags pinned, set per-frame intensity, and bake the direction into the
            // entity transform (the engine derives light direction from LocalToWorld forward).
            sunLight.Type = LightType.Directional;
            sunLight.CastShadows = true;
            sunLight.Intensity = Math.Max(Vector3.Dot(Vectors.Down, sunForward), 0);
            moonLight.Type = LightType.Directional;
            moonLight.CastShadows = false;
            moonLight.Intensity = 0.5f * Math.Max(Vector3.Dot(Vectors.Down, moonForward), 0);

            entityManager.GetComponent<LocalToWorld>(sunEntity).Matrix = Matrix.CreateFromQuaternion(Utilities.LookRotation(sunForward, Vectors.Up));
            entityManager.GetComponent<LocalToWorld>(moonEntity).Matrix = Matrix.CreateFromQuaternion(Utilities.LookRotation(moonForward, Vectors.Up));

            gameContext.Archetypes.M2PointLightsArchetype.ParallelForEachState<LightingManager, Light, AnimatedM2Light>(this, static (that, itr, thread, start, end,
                lights, m2Lights) =>
            {
                for (int i = start; i < end; ++i)
                {
                    var length = m2Lights[i].M2.sequences[0].duration;
                    ref var light = ref lights[i];
                    ref var time = ref m2Lights[i]._time;
                    light.Type = LightType.Point;
                    light.AttenuationStart = AnimationSystem.Get(0, ref m2Lights[i].M2Light.attenuation_start, 0, time, Lerp);
                    light.AttenuationEnd = AnimationSystem.Get(0, ref m2Lights[i].M2Light.attenuation_end, 0, time, Lerp) * 2 /* default barely affects anything, so *2 */;
                    light.Intensity = AnimationSystem.Get(0, ref m2Lights[i].M2Light.diffuse_intensity, 0, time, Lerp) * 2 /* default barely affects anything, so *2 */;
                    light.Color = new Vector4(AnimationSystem.Get<Vector3>(0, ref m2Lights[i].M2Light.diffuse_color, Vector3.Zero, time, Vector3.Lerp), 1);

                    time += that.cachedDelta;
                    if (time >= length)
                    {
                        time -= length;
                    }
                }
            });
        }

        private void AddDust(ref FogSettings fog)
        {
            // the dust is as bright as the day
            var light = CurrentLight.GetColor(LightIntParamType.AmbientLight) + CurrentLight.GetColor(LightIntParamType.GeneralLightning) * 0.5f;
            var color = new Vector4(Vector3.Min(DustColor * light.XYZ(), Vector3.One), 1);
            fog.Color = Vector4.Lerp(fog.Color, color, Dust);
            fog.HeightColor = Vector4.Lerp(fog.HeightColor, color, Dust);
            fog.EndColor = Vector4.Lerp(fog.EndColor, color, Dust);
            fog.Start = Lerp(fog.Start, 0, Dust);
            fog.End = Lerp(fog.End, DustSight, Dust);
            if (fog.Density > 0)
                fog.Density += DustDensity * Dust;
        }

        private bool directionalLightsCreated;

        // Creates the sun/moon directional Light entities on first use (the direction is later baked
        // into each entity's LocalToWorld forward in Update()).
        private void EnsureDirectionalLights()
        {
            if (directionalLightsCreated)
                return;
            var directionalArchetype = entityManager.NewArchetype()
                .WithComponentData<LocalToWorld>()
                .WithComponentData<Light>();
            sunEntity = entityManager.CreateEntity(directionalArchetype, "Sun");
            moonEntity = entityManager.CreateEntity(directionalArchetype, "Moon");
            entityManager.GetComponent<Light>(sunEntity) = new Light { Type = LightType.Directional, CastShadows = true };
            entityManager.GetComponent<Light>(moonEntity) = new Light { Type = LightType.Directional, CastShadows = false };

            // shadows render only while an enabled CascadeShadowMap entity exists (see CascadeShadowMap).
            shadowConfigEntity = entityManager.CreateEntity(entityManager.NewArchetype()
                .WithComponentData<CascadeShadowMap>(), "Shadow Config");
            entityManager.GetComponent<CascadeShadowMap>(shadowConfigEntity) = CascadeShadowMap.CreateDefault();

            ambientOcclusionEntity = entityManager.CreateEntity(entityManager.NewArchetype()
                .WithComponentData<AmbientOcclusion>(), "Ambient Occlusion");
            entityManager.GetComponent<AmbientOcclusion>(ambientOcclusionEntity) = new AmbientOcclusion();
            antiAliasingEntity = entityManager.CreateEntity(entityManager.NewArchetype()
                .WithComponentData<AntiAliasing>(), "Anti-aliasing");
            entityManager.GetComponent<AntiAliasing>(antiAliasingEntity) = new AntiAliasing();
            hdrEntity = entityManager.CreateEntity(entityManager.NewArchetype()
                .WithComponentData<ToneMapping>()
                .WithComponentData<Bloom>(), "HDR and bloom");
            entityManager.GetComponent<ToneMapping>(hdrEntity) = new ToneMapping();
            entityManager.GetComponent<Bloom>(hdrEntity) = new Bloom();

            directionalLightsCreated = true;
        }

        private static float Lerp(float value1, float value2, float amount)
        {
            return (value1 * (1.0f - amount)) + (value2 * amount);
        }
    }
}
