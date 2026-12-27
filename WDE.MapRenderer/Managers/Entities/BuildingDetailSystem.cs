using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheMaths;

namespace WDE.MapRenderer.Managers.Entities;

/// <summary>From how far to how far away (from the edges of the building) this entity is what is drawn of a building:
/// the building itself near, its simpler looks further away.</summary>
public struct BuildingDetail : IComponentData
{
    public BoundingBox Building;
    public float From;
    public float To;

    /// <param name="look">0 = the building itself, 1.. = its simpler looks</param>
    public static BuildingDetail Of(in BoundingBox building, int look, int simplerLooks) => new()
    {
        Building = building,
        From = look == 0 ? 0 : Limit(in building, look),
        To = look == simplerLooks ? float.PositiveInfinity : Limit(in building, look + 1)
    };

    // something big is looked at from further away than something small, and each look has about half of the triangles
    // of the one before
    private static float Limit(in BoundingBox building, int look)
    {
        float size = (building.Maximum - building.Minimum).Length();
        return Math.Clamp(size * 2, 120, 300) * look switch { 1 => 1, 2 => 2.5f, _ => 5 };
    }

    public readonly bool IsSeenFrom(Vector3 camera, float scale)
    {
        var building = Building;
        float distance = Collision.DistanceBoxPoint(ref building, ref camera);
        return distance >= From * scale && distance < To * scale;
    }
}

/// <summary>Draws the buildings which are far away by their simpler looks.</summary>
public class BuildingDetailSystem
{
    private const float UsualViewDistance = 32;

    private readonly IEntityManager entityManager;
    private readonly CameraManager cameraManager;
    private readonly IGameProperties gameProperties;
    private readonly Archetype archetype;

    public BuildingDetailSystem(IEntityManager entityManager, CameraManager cameraManager, IGameProperties gameProperties)
    {
        this.entityManager = entityManager;
        this.cameraManager = cameraManager;
        this.gameProperties = gameProperties;
        archetype = entityManager.NewArchetype()
            .WithComponentData<BuildingDetail>()
            .WithComponentData<RenderEnabledBit>();
    }

    public void Update()
    {
        var camera = cameraManager.Position;
        float scale = gameProperties.ViewDistanceModifier / UsualViewDistance;
        var chunks = entityManager.ArchetypeIterator(archetype);
        while (chunks.MoveNext())
        {
            var chunk = chunks.Current;
            var details = chunk.DataAccess<BuildingDetail>();
            var bits = chunk.DataAccess<RenderEnabledBit>();
            for (int i = 0; i < chunk.Length; ++i)
                bits[i].SetDisabled(!details[i].IsSeenFrom(camera, scale));
        }
    }
}
