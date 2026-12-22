using TheEngine;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Interfaces;
using TheEngine.Utils;
using TheMaths;

namespace WDE.MapRenderer.Managers.Effects;

/// <summary>A spell which lasts in one place, e.g. Blizzard. The entity is where the middle of it is.</summary>
public struct SpellArea : IComponentData
{
    public uint Spell;
    public float Radius;
    /// <summary>The effects which are shown all the time, see <see cref="SpellVisualManager.StopGroup"/></summary>
    public int Group;
    /// <summary>What falls on the area, e.g. shards of ice: how many are due.</summary>
    public float ModelsDue;
    public bool IsNear;
}

/// <summary>Shows entities with <see cref="SpellArea"/> using the persistent area kits of their spells.</summary>
public sealed class SpellAreaSystem : System.IDisposable
{
    private const float ShowDistance = 100;
    private const float HideDistance = 120;
    private const int MaxModelsPerFrame = 3;
    private const float SlopeSampleDistance = 2;
    // the pictures on the ground would sink in it
    private const float GroundOffset = 0.1f;
    // the ground further than that from the middle belongs to something else, e.g. it is under a bridge
    private const float MaxHeightDifference = 15;

    private readonly Engine engine;
    private readonly IEntityManager entityManager;
    private readonly SpellVisualManager visuals;
    private readonly ChunkManager chunkManager;
    private readonly Archetype archetype;
    private readonly List<Entity> areas = new();
    private readonly Random random = new();

    public SpellAreaSystem(Engine engine,
        IEntityManager entityManager,
        SpellVisualManager visuals,
        ChunkManager chunkManager,
        EntityInspector entityInspector)
    {
        this.engine = engine;
        this.entityManager = entityManager;
        this.visuals = visuals;
        this.chunkManager = chunkManager;
        archetype = entityManager.NewArchetype()
            .WithComponentData<LocalToWorld>()
            .WithComponentData<SpellArea>();
        entityInspector.RegisterInspectorDrawer(new SpellAreaInspector());
    }

    public Entity Create(uint spell, Vector3 position, float orientation, float radius)
    {
        var entity = entityManager.CreateEntity(archetype, "Spell area"u8);
        entityManager.GetComponent<LocalToWorld>(entity).Matrix = Matrix.CreateRotationZ(orientation) * Matrix.CreateTranslation(position);
        entityManager.GetComponent<SpellArea>(entity) = new SpellArea { Spell = spell, Radius = radius };
        areas.Add(entity);
        return entity;
    }

    public void Destroy(Entity entity)
    {
        if (!areas.Remove(entity))
            return;
        visuals.StopGroup(entityManager.GetComponent<SpellArea>(entity).Group);
        entityManager.DestroyEntity(entity);
    }

    /// <summary>To call after <see cref="SpellVisualManager.Clear"/>, it removes also the effects of the areas.</summary>
    public void Restart()
    {
        foreach (var entity in areas)
        {
            ref var area = ref entityManager.GetComponent<SpellArea>(entity);
            area.Group = 0;
            area.IsNear = false;
            area.ModelsDue = 0;
        }
    }

    public void Update(float deltaMs)
    {
        if (areas.Count == 0 || visuals.Data is not { } data)
            return;
        var camera = engine.CameraManager.MainCamera.Transform.Position;
        for (int i = 0; i < areas.Count; ++i)
        {
            // a copy: starting effects creates entities, which moves the components
            var area = entityManager.GetComponent<SpellArea>(areas[i]);
            if (!data.TryGetSpell(area.Spell, out var visual, out _) || !data.TryGetKit(visual.PersistentAreaKit, out var kit))
                continue;

            var placement = entityManager.GetComponent<LocalToWorld>(areas[i]).Matrix;
            float distance = Vector3.Distance(camera, placement.Translation);
            if (!area.IsNear && distance < ShowDistance)
            {
                area.IsNear = true;
                var ground = AlignToGround(in placement);
                area.Group = visuals.PlayKitAt(visual.PersistentAreaKit, in ground);
            }
            else if (area.IsNear && distance > HideDistance)
            {
                visuals.StopGroup(area.Group);
                area.Group = 0;
                area.IsNear = false;
            }

            if (area.IsNear && kit.AreaModelRate > 0 && data.TryGetAreaModel(kit.AreaModel, out var model))
            {
                area.ModelsDue += deltaMs * visuals.TimeScale / 1000 * kit.AreaModelRate;
                for (int j = 0; j < MaxModelsPerFrame && area.ModelsDue >= 1; ++j)
                {
                    area.ModelsDue--;
                    var place = Matrix.CreateTranslation(GetRandomPlace(placement.Translation, area.Radius));
                    visuals.PlayModelAt(model, in place);
                }
                area.ModelsDue = Math.Min(area.ModelsDue, 1); // it doesn't catch up after a slow frame
            }
            entityManager.GetComponent<SpellArea>(areas[i]) = area;
        }
    }

    // most of the models are flat pictures: on a slope a half of them would be under the ground
    private Matrix AlignToGround(in Matrix placement)
    {
        var center = placement.Translation;
        float slopeX = (HeightAt(center, SlopeSampleDistance, 0) - HeightAt(center, -SlopeSampleDistance, 0)) / (2 * SlopeSampleDistance);
        float slopeY = (HeightAt(center, 0, SlopeSampleDistance) - HeightAt(center, 0, -SlopeSampleDistance)) / (2 * SlopeSampleDistance);
        var up = Vector3.Normalize(new Vector3(-slopeX, -slopeY, 1));
        var right = Vector3.Normalize(Vector3.Cross(up, Vector3.UnitX));
        var forward = Vector3.Cross(right, up);

        // the model has its own rotation first, then the axes are laid on the slope
        var tilt = Matrix.Identity;
        (tilt.M11, tilt.M12, tilt.M13) = (forward.X, forward.Y, forward.Z);
        (tilt.M21, tilt.M22, tilt.M23) = (right.X, right.Y, right.Z);
        (tilt.M31, tilt.M32, tilt.M33) = (up.X, up.Y, up.Z);
        var result = placement;
        result.Translation = default;
        result *= tilt;
        result.Translation = center + up * GroundOffset;
        return result;
    }

    private float HeightAt(Vector3 center, float x, float y)
    {
        var height = chunkManager.HeightAtPosition(center.X + x, center.Y + y, center.Z);
        // a wall or an edge is not a slope
        return height is { } z && MathF.Abs(z - center.Z) <= SlopeSampleDistance ? z : center.Z;
    }

    private Vector3 GetRandomPlace(Vector3 center, float radius)
    {
        var (sin, cos) = MathF.SinCos(random.NextSingle() * MathF.Tau);
        float distance = random.NextSingle() * radius;
        var place = center + new Vector3(cos * distance, sin * distance, 0);
        if (chunkManager.HeightAtPosition(place.X, place.Y, place.Z) is { } height && MathF.Abs(height - center.Z) < MaxHeightDifference)
            place.Z = height;
        return place;
    }

    public void Dispose()
    {
        while (areas.Count > 0)
            Destroy(areas[^1]);
    }
}
