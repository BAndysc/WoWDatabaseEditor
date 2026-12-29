using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Interfaces;
using TheMaths;
using WDE.MapRenderer.Managers;
using WDE.PacketViewer.Processing.Processors.Utils;

namespace WDE.SniffRenderer.Rendering;

/// <summary>Paints on the ground around the player how far it sees others, as the sniff tells it
/// (<see cref="SniffVisibility"/>): what is outside of the circle the server had not told the player of yet. The
/// circle is strongest at its edge and fades out towards the player.</summary>
public sealed class ReplayVisibilityRing
{
    // the edge of the circle is this strong, and nothing is left of it this many yards inside
    private const float EdgeOpacity = 0.5f;
    private const float FadeYards = 8;
    private const int TextureSize = 1024;
    private static readonly Vector4 RingColor = new(1, 0.85f, 0.3f, 1);
    // the ground this far above and below the player is painted: hills and valleys within the circle
    private const float VerticalHalf = 300;
    // only what is ground-like, not the walls
    private const float FadeAngleCos = 0.2f;

    private readonly ReplayScene scene;
    private readonly ReplayCamera camera;
    private readonly IGameContext gameContext;
    private Entity decal = Entity.Empty;
    private ITexture? texture;
    // the range which the texture was made for: how wide the fade is in it depends on that
    private float textureRange;

    /// <summary>Off = no circle is drawn</summary>
    public bool Enabled = true;

    /// <summary>How far the player sees on the map it is on now, 0 when the sniff doesn't tell</summary>
    public float Range { get; private set; }
    /// <summary>From how far the things which are seen from far away are seen, 0 when the sniff has none</summary>
    public float FarRange { get; private set; }
    // the map which the two are of
    private int rangesOfMap = int.MinValue;

    public ReplayVisibilityRing(ReplayScene scene, ReplayCamera camera, IGameContext gameContext)
    {
        this.scene = scene;
        this.camera = camera;
        this.gameContext = gameContext;
    }

    public void Update()
    {
        if (scene.MapId != rangesOfMap)
        {
            rangesOfMap = scene.MapId;
            var seen = scene.Replay.GetVisibility(scene.MapId);
            Range = seen.Range;
            FarRange = seen.FarRange;
        }
        if (!Enabled || Range <= 0 || !scene.IsOnMap || camera.PlayerPlace is not { } place)
        {
            Hide();
            return;
        }

        var entityManager = gameContext.EntityManager;
        if (decal == Entity.Empty)
        {
            decal = entityManager.CreateEntity(entityManager.NewArchetype()
                .WithComponentData<LocalToWorld>()
                .WithComponentData<Decal>(), "How far the player sees");
        }
        if (texture == null || textureRange != Range)
        {
            var old = texture;
            texture = BuildTexture(Range);
            textureRange = Range;
            entityManager.GetComponent<Decal>(decal).Albedo = texture;
            if (old != null)
                gameContext.Engine.TextureManager.DisposeTexture(old);
        }

        ref var painted = ref entityManager.GetComponent<Decal>(decal);
        painted.Disabled = false;
        painted.Color = RingColor;
        painted.FadeAngleCos = FadeAngleCos;
        painted.Unlit = true; // seen at night too
        painted.SkipModels = true; // on the ground, not on who stands there
        painted.ClampU = painted.ClampV = true;
        entityManager.GetComponent<LocalToWorld>(decal).Matrix =
            Matrix.CreateScale(Range, Range, VerticalHalf) * Matrix.CreateTranslation(new Vector3(place.X, place.Y, place.Z));
    }

    public void Hide()
    {
        if (decal != Entity.Empty)
            gameContext.EntityManager.GetComponent<Decal>(decal).Disabled = true;
    }

    public void Dispose()
    {
        if (decal != Entity.Empty && gameContext.EntityManager.Exist(decal))
            gameContext.EntityManager.DestroyEntity(decal);
        decal = Entity.Empty;
        if (texture != null)
            gameContext.Engine.TextureManager.DisposeTexture(texture);
        texture = null;
    }

    /// <summary>A circle which fills the texture: nothing in the middle, more and more towards its edge, nothing
    /// outside of it.</summary>
    private ITexture BuildTexture(float range)
    {
        // which part of the radius the fade takes
        float fade = Math.Clamp(FadeYards / range, 0.01f, 1);
        float pixel = 2f / TextureSize;
        var pixels = new uint[TextureSize * TextureSize];
        for (int y = 0; y < TextureSize; ++y)
        {
            float v = (y + 0.5f) / TextureSize * 2 - 1;
            for (int x = 0; x < TextureSize; ++x)
            {
                float u = (x + 0.5f) / TextureSize * 2 - 1;
                float distance = MathF.Sqrt(u * u + v * v);
                // (the edge itself is a pixel wide, not a staircase; a pixel of nothing is left around it)
                float inside = Math.Clamp((1 - pixel - distance) / pixel, 0, 1);
                float strength = Math.Clamp((distance - (1 - pixel - fade)) / fade, 0, 1);
                uint alpha = (uint)(EdgeOpacity * strength * inside * 255 + 0.5f);
                pixels[y * TextureSize + x] = alpha << 24 | 0x00FFFFFF;
            }
        }
        return gameContext.Engine.TextureManager.CreateTexture(pixels, TextureSize, TextureSize);
    }
}
