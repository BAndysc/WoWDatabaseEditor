using System.Runtime.InteropServices;
using TheEngine;
using TheEngine.Components;
using TheEngine.Data;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Interfaces;
using TheEngine.Managers;
using TheEngine.Resources;
using TheEngine.Structures;
using TheEngine.Utils;
using TheMaths;
using Veldrid;
using Constants = WDE.MapRenderer.StaticData.Constants;
using WDE.MapRenderer.StaticData;
using WDE.MpqReader.DBC;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers.Clutter;

/// <summary>Grows the ground clutter around the camera: an entity with a single mesh for each part of the
/// terrain. The meshes are refilled when the camera moves on, so their number doesn't grow.</summary>
public sealed class GroundClutterSystem : IDisposable
{
    private const int CellsInTile = Constants.ChunksInBlockX;
    private const int SquaresInCell = 8;
    private const int MaxCellsPerFrame = 3;
    private const int MaxVertices = ushort.MaxValue;
    // steeper ground stays bare
    private const float MinNormalZ = 0.4f;
    private const string ModelsDirectory = "World\\NoDXT\\Detail\\";

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    public struct ClutterMaterialData
    {
        public float alphaTest;
        public float fadeStart;
        public float fadeEnd;
        public float padding;
    }

    private sealed class ClutterModel
    {
        public bool Loaded;
        public bool AlignToTerrain;
        public UniversalVertex[] Vertices = Array.Empty<UniversalVertex>();
        public ushort[] Indices = Array.Empty<ushort>();
        public ITexture? Texture; // the vertices have just its index
    }

    private struct Cell
    {
        public ChunkInstance Tile;
        public int Row;
        public int Column;
        public Entity Entity; // empty when nothing grows there
        public IMesh? Mesh;
    }

    private readonly Engine engine;
    private readonly IEntityManager entityManager;
    private readonly IMeshManager meshManager;
    private readonly ChunkManager chunkManager;
    private readonly CameraManager cameraManager;
    private readonly MdxManager mdxManager;
    private readonly WoWTextureManager textureManager;
    private readonly IGameProperties gameProperties;
    private readonly GroundEffectTextureStore effects;
    private readonly GroundEffectDoodadStore doodads;

    private readonly Archetype cellArchetype;
    private readonly Entity settingsEntity;
    private readonly Material<ClutterMaterialData> material;

    private readonly Dictionary<uint, ClutterModel> models = new();
    private readonly List<Cell> cells = new();
    private readonly HashSet<(int, int)> grown = new();
    private readonly List<IMesh> freeMeshes = new();
    private float grownDensity;

    private UniversalVertex[] vertices = new UniversalVertex[4096];
    private ushort[] indices = new ushort[4096];
    private int verticesCount;
    private int indicesCount;

    public GroundClutterSystem(Engine engine,
        IEntityManager entityManager,
        IMeshManager meshManager,
        ChunkManager chunkManager,
        CameraManager cameraManager,
        MdxManager mdxManager,
        WoWTextureManager textureManager,
        IGameProperties gameProperties,
        GroundEffectTextureStore effects,
        GroundEffectDoodadStore doodads,
        Archetypes archetypes,
        EntityInspector entityInspector)
    {
        this.engine = engine;
        this.entityManager = entityManager;
        this.meshManager = meshManager;
        this.chunkManager = chunkManager;
        this.cameraManager = cameraManager;
        this.mdxManager = mdxManager;
        this.textureManager = textureManager;
        this.gameProperties = gameProperties;
        this.effects = effects;
        this.doodads = doodads;

        cellArchetype = archetypes.TerrainEntityArchetype.WithComponentData<GroundClutterCell>();
        entityInspector.RegisterInspectorDrawer(new GroundClutterInspector());
        entityInspector.RegisterInspectorDrawer(new GroundClutterCellInspector());

        var shader = engine.ShaderManager.LoadShader("data/clutter.json");
        var pipeline = engine.PipelineManager.CreatePipeline(shader, PrimitiveTopology.TriangleList, new GraphicsPipelineDescription()
        {
            BlendState = BlendStateDescription.SingleDisabled,
            DepthStencilState = DepthStencilStateDescription.DepthOnlyLessEqual,
            RasterizerState = RasterizerStateDescription.CullNone
        }, false);
        material = engine.MaterialManager.CreateMaterial<ClutterMaterialData>(pipeline);

        settingsEntity = entityManager.CreateEntity(entityManager.NewArchetype().WithComponentData<GroundClutter>(), "Ground clutter"u8);
        entityManager.GetComponent<GroundClutter>(settingsEntity) = new GroundClutter();

        chunkManager.ChunkUnloading += OnChunkUnloading;
    }

    private void OnChunkUnloading(ChunkInstance tile)
    {
        for (int i = cells.Count - 1; i >= 0; --i)
        {
            if (cells[i].Tile == tile)
                RemoveCell(i);
        }
    }

    public void Update()
    {
        ref var component = ref entityManager.GetComponent<GroundClutter>(settingsEntity);
        component.Enabled = !gameProperties.DisableGroundClutter;
        var settings = component;

        if (!settings.Enabled || !chunkManager.RenderTerrain || settings.Density != grownDensity)
        {
            for (int i = cells.Count - 1; i >= 0; --i)
                RemoveCell(i);
            grownDensity = settings.Density;
            if (!settings.Enabled || !chunkManager.RenderTerrain)
                return;
        }

        var data = new ClutterMaterialData()
        {
            alphaTest = settings.AlphaTest,
            fadeStart = settings.Distance * 0.7f,
            fadeEnd = settings.Distance
        };
        // field by field: Equals of a struct which doesn't have its own makes objects of both, every frame
        var shown = material.MaterialData;
        if (shown.alphaTest != data.alphaTest || shown.fadeStart != data.fadeStart || shown.fadeEnd != data.fadeEnd)
            material.SetMaterialData(ref data);

        var camera = cameraManager.Position;
        for (int i = cells.Count - 1; i >= 0; --i)
        {
            // a bit farther than where they appear, so the ones at the edge don't come and go
            if (DistanceToCell(camera, ToMapCell(cells[i].Tile.X, cells[i].Row), ToMapCell(cells[i].Tile.Z, cells[i].Column)) > settings.Distance + Constants.UnitSize)
                RemoveCell(i);
        }

        int cameraRow = (int)MathF.Floor((Constants.MapSize / 2 - camera.X) / Constants.ChunkSize);
        int cameraColumn = (int)MathF.Floor((Constants.MapSize / 2 - camera.Y) / Constants.ChunkSize);
        int radius = (int)MathF.Ceiling(settings.Distance / Constants.ChunkSize);
        int left = MaxCellsPerFrame;
        // from the camera outwards
        for (int ring = 0; ring <= radius; ++ring)
        {
            for (int row = -ring; row <= ring; ++row)
            {
                int step = Math.Abs(row) == ring ? 1 : Math.Max(1, 2 * ring);
                for (int column = -ring; column <= ring; column += step)
                {
                    int mapRow = cameraRow + row, mapColumn = cameraColumn + column;
                    if (grown.Contains((mapRow, mapColumn)) || DistanceToCell(camera, mapRow, mapColumn) > settings.Distance)
                        continue;
                    if (TryGrow(mapRow, mapColumn, camera.Z, in settings) && --left == 0)
                        return;
                }
            }
        }
    }

    private static int ToMapCell(int tile, int cell) => tile * CellsInTile + cell;

    private static float DistanceToCell(Vector3 camera, int mapRow, int mapColumn)
    {
        float x = Constants.MapSize / 2 - mapRow * Constants.ChunkSize;
        float y = Constants.MapSize / 2 - mapColumn * Constants.ChunkSize;
        float dx = Math.Max(0, Math.Max(camera.X - x, x - Constants.ChunkSize - camera.X));
        float dy = Math.Max(0, Math.Max(camera.Y - y, y - Constants.ChunkSize - camera.Y));
        return MathF.Sqrt(dx * dx + dy * dy);
    }

    private void RemoveCell(int index)
    {
        var cell = cells[index];
        cells[index] = cells[^1];
        cells.RemoveAt(cells.Count - 1);
        grown.Remove((ToMapCell(cell.Tile.X, cell.Row), ToMapCell(cell.Tile.Z, cell.Column)));
        if (cell.Mesh != null)
        {
            entityManager.DestroyEntity(cell.Entity);
            freeMeshes.Add(cell.Mesh);
        }
    }

    // false: not now
    private bool TryGrow(int mapRow, int mapColumn, float cameraHeight, in GroundClutter settings)
    {
        if (mapRow < 0 || mapColumn < 0)
            return false;
        var tile = chunkManager.GetLoadedTerrain(mapRow / CellsInTile, mapColumn / CellsInTile);
        if (tile?.groundEffects == null)
            return false;
        var cell = new Cell { Tile = tile, Row = mapRow % CellsInTile, Column = mapColumn % CellsInTile };
        float baseHeight = tile.middleHeights![SquareIndex(in cell, 0, 0)];
        if (cameraHeight - baseHeight > settings.Distance + 2 * Constants.ChunkSize)
            return false; // flying high above
        if (!AreModelsLoaded(in cell))
            return false;

        int doodadsCount = Generate(in cell, settings.Density, baseHeight);
        if (doodadsCount > 0)
            CreateEntity(ref cell, doodadsCount, baseHeight);
        cells.Add(cell);
        grown.Add((mapRow, mapColumn));
        return doodadsCount > 0;
    }

    private static int SquareIndex(in Cell cell, int row, int column)
        => (cell.Row * SquaresInCell + row) * ChunkInstance.SquaresInRow + cell.Column * SquaresInCell + column;

    private void CreateEntity(ref Cell cell, int doodadsCount, float baseHeight)
    {
        IMesh mesh;
        if (freeMeshes.Count > 0)
        {
            mesh = freeMeshes[^1];
            freeMeshes.RemoveAt(freeMeshes.Count - 1);
        }
        else
            mesh = meshManager.CreateMesh(new MeshData(Array.Empty<Vector3>(), null, null, Array.Empty<ushort>()));
        mesh.SetGeometry(vertices.AsSpan(0, verticesCount), indices.AsSpan(0, indicesCount));

        var corner = (cell.Tile.X, cell.Tile.Z).ChunkToWoWPosition() - new Vector3(cell.Row, cell.Column, 0) * Constants.ChunkSize;
        var localToWorld = new LocalToWorld() { Matrix = Matrix.CreateTranslation(corner with { Z = baseHeight }) };
        var bounds = RenderManager.LocalToWorld((MeshBounds)mesh.Bounds, localToWorld);

        var entity = entityManager.CreateEntity(cellArchetype, "Clutter"u8);
        entityManager.GetComponent<LocalToWorld>(entity) = localToWorld;
        entityManager.GetComponent<WorldMeshBounds>(entity) = bounds;
        entityManager.GetComponent<GroundClutterCell>(entity) = new GroundClutterCell()
        {
            TileX = cell.Tile.X,
            TileZ = cell.Tile.Z,
            Row = cell.Row,
            Column = cell.Column,
            Doodads = doodadsCount
        };
        entityManager.AddArrayComponent(entity, new MeshRenderer()
        {
            Mesh = mesh,
            SubMeshId = 0,
            Material = material,
            WorldBounds = bounds,
            DontCastShadows = true,
            // baked shadows of the terrain
            InstanceData = new Int4((int)engine.TextureManager.GetBindlessIndex(cell.Tile.splatMapTex), cell.Row * CellsInTile + cell.Column, 0, 0)
        });
        entityManager.SetParent(entity, settingsEntity);
        cell.Entity = entity;
        cell.Mesh = mesh;
    }

    private unsafe bool AreModelsLoaded(in Cell cell)
    {
        bool all = true;
        uint previous = 0;
        for (int row = 0; row < SquaresInCell; ++row)
        {
            for (int column = 0; column < SquaresInCell; ++column)
            {
                uint id = cell.Tile.groundEffects![SquareIndex(in cell, row, column)];
                if (id == previous || !effects.TryGetValue(id, out var effect))
                    continue;
                previous = id;
                for (int i = 0; i < GroundEffectTexture.DoodadsCount; ++i)
                {
                    uint doodad = effect->DoodadId[i];
                    if (doodad == 0)
                        continue;
                    if (!models.TryGetValue(doodad, out var model))
                    {
                        models[doodad] = model = new ClutterModel();
                        LoadModel(doodad, model).FireAndForget();
                    }
                    all &= model.Loaded;
                }
            }
        }
        return all;
    }

    private async ValueTask LoadModel(uint id, ClutterModel model)
    {
        try
        {
            if (GetModelPath(id, model) is not { } path)
                return;
            var loaded = await mdxManager.LoadM2File(path);
            if (loaded is not { } file || file.Item1.textures.Length == 0)
                return;
            var (m2, skin) = file;
            var texture = await textureManager.GetTexture(m2.textures[0].filename.AsString());
            uint textureIndex = (uint)textureManager.GetBindlessIndex(texture, m2.textures[0].flags);

            var modelVertices = new UniversalVertex[skin.Vertices.Length];
            for (int i = 0; i < modelVertices.Length; ++i)
            {
                ref readonly var vertex = ref m2.vertices[skin.Vertices[i]];
                modelVertices[i] = new UniversalVertex() { position = vertex.pos, uv1 = vertex.tex_coord1, color = uint.MaxValue, color2 = textureIndex };
            }
            model.Texture = texture;
            model.Vertices = modelVertices;
            model.Indices = skin.Indices.AsSpan(0, skin.Indices.Length).ToArray();
        }
        finally
        {
            model.Loaded = true; // a broken one is empty
        }
    }

    private unsafe FileId? GetModelPath(uint id, ClutterModel model)
    {
        if (!doodads.TryGetValue(id, out var doodad))
            return null;
        model.AlignToTerrain = (doodad->Flags & GroundEffectDoodadFlags.AlignToTerrain) != 0;
        return doodad->ModelFileId != 0 ? new FileId(doodad->ModelFileId) : ModelsDirectory + doodad->Model.ToString();
    }

    private unsafe int Generate(in Cell cell, float density, float baseHeight)
    {
        verticesCount = 0;
        indicesCount = 0;
        int count = 0;
        var tile = cell.Tile;
        for (int row = 0; row < SquaresInCell; ++row)
        {
            for (int column = 0; column < SquaresInCell; ++column)
            {
                int square = SquareIndex(in cell, row, column);
                if (!effects.TryGetValue(tile.groundEffects![square], out var effect))
                    continue;

                float middle = tile.middleHeights![square];
                float topLeft = tile.GetCornerHeight(cell.Row, cell.Column, row, column);
                float topRight = tile.GetCornerHeight(cell.Row, cell.Column, row, column + 1);
                float bottomLeft = tile.GetCornerHeight(cell.Row, cell.Column, row + 1, column);
                float bottomRight = tile.GetCornerHeight(cell.Row, cell.Column, row + 1, column + 1);

                var random = new ClutterRandom(tile.X * ChunkInstance.SquaresInRow + cell.Row * SquaresInCell + row,
                    tile.Z * ChunkInstance.SquaresInRow + cell.Column * SquaresInCell + column);
                var ids = new ReadOnlySpan<uint>(effect->DoodadId, GroundEffectTexture.DoodadsCount);
                var weights = new ReadOnlySpan<uint>(effect->DoodadWeight, GroundEffectTexture.DoodadsCount);
                int inSquare = ClutterPlacement.GetCount(effect->Density, density, random.Next());
                for (int i = 0; i < inSquare; ++i)
                {
                    uint doodad = ClutterPlacement.Pick(ids, weights, random.Next());
                    float down = random.Next();
                    float right = random.Next();
                    float angle = random.Next() * MathF.Tau;
                    float scale = 0.67f + random.Next() * 0.66f;
                    if (doodad == 0 || !models.TryGetValue(doodad, out var model) || model.Vertices.Length == 0)
                        continue;
                    if (verticesCount + model.Vertices.Length > MaxVertices)
                        return count;

                    float height = ClutterPlacement.GetHeight(middle, topLeft, topRight, bottomLeft, bottomRight, down, right, out var normal);
                    if (normal.Z < MinNormalZ)
                        continue;
                    var position = new Vector3(-(row + down) * Constants.UnitSize, -(column + right) * Constants.UnitSize, height - baseHeight);
                    AddModel(model, position, normal, angle, scale);
                    count++;
                }
            }
        }
        return count;
    }

    private void AddModel(ClutterModel model, Vector3 position, Vector3 normal, float angle, float scale)
    {
        if (vertices.Length < verticesCount + model.Vertices.Length)
            Array.Resize(ref vertices, Math.Max(vertices.Length * 2, verticesCount + model.Vertices.Length));
        if (indices.Length < indicesCount + model.Indices.Length)
            Array.Resize(ref indices, Math.Max(indices.Length * 2, indicesCount + model.Indices.Length));

        var rotation = Quaternion.CreateFromAxisAngle(Vector3.UnitZ, angle);
        if (model.AlignToTerrain && normal.Z < 0.9999f)
        {
            var axis = Vector3.Normalize(Vector3.Cross(Vector3.UnitZ, normal));
            rotation = Quaternion.Concatenate(rotation, Quaternion.CreateFromAxisAngle(axis, MathF.Acos(normal.Z)));
        }

        for (int i = 0; i < model.Vertices.Length; ++i)
        {
            ref var vertex = ref vertices[verticesCount + i];
            vertex = model.Vertices[i];
            vertex.position = position + Vector3.Transform(vertex.position * scale, rotation);
            // lit like the ground it grows from
            vertex.normal = normal;
        }
        for (int i = 0; i < model.Indices.Length; ++i)
            indices[indicesCount + i] = (ushort)(verticesCount + model.Indices[i]);
        verticesCount += model.Vertices.Length;
        indicesCount += model.Indices.Length;
    }

    public void Dispose()
    {
        chunkManager.ChunkUnloading -= OnChunkUnloading;
        for (int i = cells.Count - 1; i >= 0; --i)
            RemoveCell(i);
        entityManager.DestroyEntity(settingsEntity);
        foreach (var mesh in freeMeshes)
            meshManager.DisposeMesh(mesh);
        freeMeshes.Clear();
    }
}
