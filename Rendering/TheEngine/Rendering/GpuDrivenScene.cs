using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Entities;
using TheEngine.Handles;
using TheEngine.Managers;
using TheEngine.Resources;
using TheEngine.Structures;
using TheEngine.Vulkan;
using TheMaths;
using VkIndexType = Silk.NET.Vulkan.IndexType;
using VMASharp;

namespace TheEngine.Rendering;

/// <summary>
/// GPU-driven culling and drawing of the object stage's renderers.
///
/// Every renderer has a resident slot (<see cref="ResidentInstances"/>). Here each slot also gets its
/// world box, two eligibility flags decided on the CPU (camera: the entity passed the CPU's entity
/// cull and is not hidden; shadow: enabled, not hidden, opaque) and its draw group - renderers with the
/// same mesh, submesh and material, which share one indirect draw command per view. All of it is
/// uploaded only when it changes. Each frame a compute shader (internalShaders/gpu_cull.comp) tests
/// every slot against the camera frustum and the shadow cascades and appends the visible slots to
/// their group's command, and every pass draws with one multi-draw-indirect per run of groups that
/// share a shader + pipeline + index type, instead of a CPU-built list and one draw per batch.
///
/// The CPU still walks all renderers once per frame (<see cref="Sync"/>), but only to compare them
/// with the mirror - no per-renderer frustum test, sort or per-frame instancing upload. Render-thread only.
/// </summary>
internal sealed unsafe class GpuDrivenScene : IDisposable
{
    public const int MaxViews = 1 + CascadedShadowMapManager.CascadeCount; // camera + shadow cascades
    public const uint FlagCamera = 1;
    public const uint FlagShadow = 2;
    private const int CommandSize = 20; // VkDrawIndexedIndirectCommand

    [StructLayout(LayoutKind.Sequential)]
    internal struct CullData : IEquatable<CullData>
    {
        public Vector3 Min;
        public uint Flags;
        public Vector3 Max;
        public uint Group;

        public bool Equals(CullData other) => Min == other.Min && Max == other.Max && Flags == other.Flags && Group == other.Group;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct GroupGpu
    {
        public uint DrawIndex; // uint.MaxValue = not drawn
        public uint First;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct DrawGpu
    {
        public uint IndexCount;
        public uint FirstIndex;
        public int VertexOffset;
        public uint First;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IndirectCommand
    {
        public uint IndexCount, InstanceCount, FirstIndex;
        public int VertexOffset;
        public uint FirstInstance;
    }

    private struct Group
    {
        public ulong SortKey;
        public MaterialHandle Material;
        public MeshHandle Mesh;
        public int SubMesh;
        public bool Opaque;
        public int Members;
        public int DrawIndex;
        public bool InUse;
    }

    internal sealed class Run
    {
        public readonly int FirstDraw;
        public readonly int Count;
        public readonly Material Material;
        public readonly IShaderPass Pass;
        public readonly VkIndexType IndexType;
        // the compaction segments [FirstSegment, FirstSegment + SegmentCount) that make up this run (0 = not compacted)
        public int FirstSegment;
        public int SegmentCount;

        public Run(int firstDraw, int count, Material material, IShaderPass pass, VkIndexType indexType)
        {
            FirstDraw = firstDraw;
            Count = count;
            Material = material;
            Pass = pass;
            IndexType = indexType;
        }
    }

    private readonly Engine engine;
    private readonly VulkanRenderBackend backend;
    private readonly ResidentInstances resident;

    private readonly VulkanResidentArray<CullData> culls;
    private readonly VulkanResidentArray<GroupGpu> groupsGpu;
    private readonly VulkanResidentArray<DrawGpu> drawsGpu;
    private readonly VulkanResidentArray<IndirectCommand> commands;
    private readonly VulkanResidentArray<uint> outSlots;

    // per slot
    private CullData[] cull = new CullData[4096];
    private int[] slotGroup = new int[4096];
    private int[] seenFrame = new int[4096];
    private int[] activeIndex = new int[4096];
    private bool[] cullDirty = new bool[4096];
    private readonly List<int> active = new();
    private readonly List<int> cullDirtySlots = new();
    private int frame;

    // groups (stable ids) and the draw layout (non-empty groups, sorted for batching)
    private Group[] groups = new Group[256];
    private int groupCount;
    private readonly Stack<int> freeGroups = new();
    private readonly Dictionary<(ulong sortKey, int material), int> groupByKey = new();
    private bool layoutDirty = true;
    private int geometryVersion = -1;
    private int drawCount;
    private int opaqueDrawCount;
    private int memberCount;
    private int[] drawGroup = Array.Empty<int>();
    private DrawGpu[] drawParams = Array.Empty<DrawGpu>();
    private VkIndexType[] drawIndexType = Array.Empty<VkIndexType>();
    private IVulkanBuffer?[] drawVertices = Array.Empty<IVulkanBuffer?>();
    private IVulkanBuffer?[] drawIndices = Array.Empty<IVulkanBuffer?>();
    private readonly Dictionary<(ShaderPassType, bool transparent), List<Run>> runs = new();

    private int viewCount;
    private CullData[] packedCull = new CullData[256];

    // Compaction (drawIndirectCount): after culling, each segment's non-empty commands are packed to its
    // front in order and counted, so the draws skip the (mostly empty) per-group commands. A segment is a
    // range of draws no pass splits across two runs, so every run is drawn as whole segments.
    private readonly bool compact;
    private readonly VulkanResidentArray<IndirectCommand> compactCommands;
    private readonly VulkanResidentArray<uint> counts;
    private readonly VulkanResidentArray<ulong> segmentsGpu; // per segment: first draw | end draw << 32
    private readonly List<(int start, int end)> segments = new();
    private bool segmentsValid;

    // Stats readback: the CPU never sees what the GPU culled, so every StatsInterval frames the culled commands
    // are copied to a mapped host buffer, together with the (view, draw range) list that frame drew; once its
    // submission completed they are summed the way the CPU path counts (every drawn pass and view).
    private const int StatsInterval = 30;
    private Silk.NET.Vulkan.Buffer statsBuffer;
    private VmaAllocation statsMemory;
    private IndirectCommand* statsMapped;
    private int statsCapacity; // in commands
    private ulong statsSubmission; // 0 = no copy in flight
    private int statsFramesSince;
    private bool statsRecording;
    private readonly List<(int view, int firstDraw, int count, int drawCount)> statsRanges = new();

    /// <summary>Draw commands with any instance, summed over every drawn view and pass (as of the last readback).</summary>
    public int StatsBatches { get; private set; }
    /// <summary>Instances drawn minus <see cref="StatsBatches"/>: draws saved by instancing.</summary>
    public int StatsInstancingSaved { get; private set; }
    public long StatsIndices { get; private set; }

    public GpuDrivenScene(Engine engine, VulkanRenderBackend backend, ResidentInstances resident)
    {
        this.engine = engine;
        this.backend = backend;
        this.resident = resident;
        culls = new VulkanResidentArray<CullData>(backend, 4096, "gpu cull data");
        groupsGpu = new VulkanResidentArray<GroupGpu>(backend, 1024, "gpu cull groups");
        drawsGpu = new VulkanResidentArray<DrawGpu>(backend, 1024, "gpu cull draws");
        commands = new VulkanResidentArray<IndirectCommand>(backend, 1024 * MaxViews, "gpu cull commands", BufferUsageFlags.IndirectBufferBit);
        outSlots = new VulkanResidentArray<uint>(backend, 4096 * MaxViews, "gpu cull slot lists");
        compact = backend.Context.SupportsDrawIndirectCount && Environment.GetEnvironmentVariable("THEENGINE_GPU_COMPACT") != "0";
        compactCommands = new VulkanResidentArray<IndirectCommand>(backend, 1024 * MaxViews, "gpu cull compact commands", BufferUsageFlags.IndirectBufferBit);
        counts = new VulkanResidentArray<uint>(backend, 256 * MaxViews, "gpu cull counts", BufferUsageFlags.IndirectBufferBit);
        segmentsGpu = new VulkanResidentArray<ulong>(backend, 256, "gpu cull segments");
        Array.Fill(slotGroup, -1);
        Array.Fill(activeIndex, -1);
    }

    /// <summary>Whether the backend can draw this way at all (multi-draw indirect).</summary>
    public static bool IsSupported(VulkanRenderBackend backend) => backend.Context.SupportsMultiDrawIndirect;

    /// <summary>Whether this is the faster path on the backend: it also needs drawIndirectCount. Without the
    /// count every command is drawn, culled ones included, which on MoltenVK means one encoded Metal draw per
    /// command per view (~125k a frame over Dalaran, 35 ms of submit) - CPU culling is ~5x faster there.</summary>
    public static bool IsRecommended(VulkanRenderBackend backend) =>
        IsSupported(backend) && backend.Context.SupportsDrawIndirectCount;

    /// <summary>Per-thread output of <see cref="TrySyncFast"/>, merged by <see cref="MergeThread"/>.</summary>
    internal sealed class SyncThread
    {
        public readonly List<int> InstanceDirty = new();
        public readonly List<int> CullDirty = new();
        public int Slow;
        public float ShadowReach;
        /// <summary>A caster whose bounds can't be true (see ObjectDrawRenderStage.MaxCasterReachBeyond), if there was one</summary>
        public Entity BrokenCaster;
    }

    // per slot: the material handle whose MaterialArrayIndex was cached, and that index
    private MaterialHandle[] slotMaterial = new MaterialHandle[4096];
    private int[] slotMaterialIndex = new int[4096];
    private int materialVersion = -1;
    private bool materialsChanged;

    public void BeginSync()
    {
        frame++;
        int version = Volatile.Read(ref MaterialManager.Version);
        materialsChanged = version != materialVersion;
        materialVersion = version;
    }

    /// <summary>
    /// The common case of <see cref="Sync"/>: the renderer already owns its slot, its group and material
    /// are unchanged - only compares its transform, data and world cull <paramref name="box"/>. Safe on several
    /// threads at once for distinct renderers. Returns false when the renderer needs the full <see cref="Sync"/> (sequential).
    /// </summary>
    public bool TrySyncFast(ref MeshRenderer renderer, Entity entity, int rendererIndex, in LocalToWorld localToWorld, in BoundingBox box, uint flags, SyncThread thread)
    {
        int slot = renderer.ResidentSlot - 1;
        if (materialsChanged || (uint)slot >= (uint)cull.Length || !resident.Owns(slot, entity, rendererIndex) ||
            activeIndex[slot] < 0 || slotMaterial[slot] != renderer.MaterialHandle)
            return false;
        int materialIndex = slotMaterialIndex[slot];
        int group = slotGroup[slot];
        if (materialIndex >= 0)
        {
            if (group < 0)
                return false;
            ref readonly var g = ref groups[group];
            if (g.SortKey != renderer.SortKey.Value || g.Material != renderer.MaterialHandle)
                return false;
        }
        else
        {
            if (group >= 0)
                return false;
            flags = 0;
        }

        seenFrame[slot] = frame;
        resident.UpdateOwned(slot, in localToWorld, in renderer.InstanceData, materialIndex, thread.InstanceDirty);
        var data = new CullData
        {
            Min = box.Minimum,
            Flags = flags,
            Max = box.Maximum,
            Group = group < 0 ? 0 : (uint)group,
        };
        if (!cull[slot].Equals(data))
        {
            cull[slot] = data;
            if (!cullDirty[slot])
            {
                cullDirty[slot] = true;
                thread.CullDirty.Add(slot);
            }
        }
        return true;
    }

    /// <summary>Whether the renderer was already recorded this frame (by <see cref="TrySyncFast"/>).</summary>
    public bool SyncedThisFrame(in MeshRenderer renderer, Entity entity, int rendererIndex)
    {
        int slot = renderer.ResidentSlot - 1;
        return (uint)slot < (uint)cull.Length && seenFrame[slot] == frame && resident.Owns(slot, entity, rendererIndex);
    }

    /// <summary>Takes a worker's dirty slots (render thread, after the parallel pass).</summary>
    public void MergeThread(SyncThread thread)
    {
        cullDirtySlots.AddRange(thread.CullDirty);
        thread.CullDirty.Clear();
        resident.AddDirty(thread.InstanceDirty);
    }

    /// <summary>Records the renderer's current state (<paramref name="box"/>: its world-space cull box): assigns its slot and group if needed (sequential).</summary>
    public void Sync(ref MeshRenderer renderer, Entity entity, int rendererIndex, in LocalToWorld localToWorld, in BoundingBox box, Material material, uint flags)
    {
        int slot = resident.Ensure(ref renderer, entity, rendererIndex, in localToWorld, material.MaterialArrayIndex);
        if (slot >= cull.Length)
            GrowSlots(Math.Max(slot + 1, cull.Length * 2));
        seenFrame[slot] = frame;
        slotMaterial[slot] = renderer.MaterialHandle;
        slotMaterialIndex[slot] = material.MaterialArrayIndex;
        if (activeIndex[slot] < 0)
        {
            activeIndex[slot] = active.Count;
            active.Add(slot);
        }

        int group = slotGroup[slot];
        if (material.MaterialArrayIndex < 0)
        {
            // a material never registered (e.g. a model with 0 materials) is not drawable
            flags = 0;
            if (group >= 0)
                LeaveGroup(slot);
            group = -1;
        }
        else
        {
            var sortKey = renderer.SortKey.Value;
            if (group < 0 || groups[group].SortKey != sortKey || groups[group].Material != renderer.MaterialHandle)
            {
                if (group >= 0)
                    LeaveGroup(slot);
                group = JoinGroup(slot, sortKey, ref renderer);
            }
        }

        var data = new CullData
        {
            Min = box.Minimum,
            Flags = flags,
            Max = box.Maximum,
            Group = group < 0 ? 0 : (uint)group,
        };
        if (!cull[slot].Equals(data))
        {
            cull[slot] = data;
            MarkCullDirty(slot);
        }
    }

    /// <summary>Stops drawing the slots no renderer claimed this frame (removed renderers / entities).</summary>
    public void EndSync()
    {
        for (int i = active.Count - 1; i >= 0; --i)
        {
            int slot = active[i];
            if (seenFrame[slot] == frame)
                continue;
            if (slotGroup[slot] >= 0)
                LeaveGroup(slot);
            if (!cull[slot].Equals(default))
            {
                cull[slot] = default;
                MarkCullDirty(slot);
            }
            int last = active[^1];
            active[i] = last;
            activeIndex[last] = i;
            active.RemoveAt(active.Count - 1);
            activeIndex[slot] = -1;
        }
    }

    /// <summary>Queues this frame's changes for upload (after <see cref="ResidentInstances.Flush"/>).</summary>
    public void Flush()
    {
        int geometry = Volatile.Read(ref MeshGeometry.Version);
        if (layoutDirty)
            RebuildLayout();
        else if (geometry != geometryVersion)
            RefreshDrawParams(onlyIfChanged: true);
        geometryVersion = geometry;

        culls.EnsureCapacity(resident.SlotCount);
        commands.EnsureCapacity(Math.Max(1, MaxViews * drawCount));
        outSlots.EnsureCapacity(Math.Max(1, MaxViews * memberCount));
        if (compact)
        {
            if (!segmentsValid)
                BuildSegments();
            compactCommands.EnsureCapacity(Math.Max(1, MaxViews * drawCount));
            counts.EnsureCapacity(Math.Max(1, MaxViews * segments.Count));
        }

        int count = cullDirtySlots.Count;
        if (count > 0)
        {
            var slots = CollectionsMarshal.AsSpan(cullDirtySlots);
            slots.Sort();
            if (packedCull.Length < count)
                packedCull = new CullData[Math.Max(count, packedCull.Length * 2)];
            for (int i = 0; i < count; ++i)
            {
                packedCull[i] = cull[slots[i]];
                cullDirty[slots[i]] = false;
            }
            culls.WriteScattered(slots, packedCull.AsSpan(0, count));
            cullDirtySlots.Clear();
        }

        // the indirect draws read the meshes' pool ranges: keep them from being reused while in flight
        for (int d = 0; d < drawCount; ++d)
        {
            drawVertices[d]?.MarkUsed();
            drawIndices[d]?.MarkUsed();
        }
    }

    /// <summary>Culls every slot into the camera's and the cascades' commands. Call outside a rendering pass, before any <see cref="Draw"/>.</summary>
    public void Dispatch(EngineCommandList cl, in Matrix cameraViewProjection, Vector3 cameraPosition, ReadOnlySpan<Matrix> cascadeViewProjections, float shadowDistance, float viewDistanceModifier, Vector4 cascadeMinCasterRadius)
    {
        viewCount = 1 + cascadeViewProjections.Length;
        if (drawCount == 0)
            return;
        Span<Vector4> planes = stackalloc Vector4[MaxViews * 6];
        WritePlanes(planes.Slice(0, 6), cameraViewProjection);
        for (int i = 0; i < cascadeViewProjections.Length; ++i)
            WritePlanes(planes.Slice((1 + i) * 6, 6), cascadeViewProjections[i]);
        var views = (IVulkanBuffer)cl.UploadTransientBuffer((ReadOnlySpan<Vector4>)planes.Slice(0, viewCount * 6));

        ResolveStats();
        var native = (VulkanCommandList)cl.Native;
        native.DispatchGpuCull(culls, groupsGpu, drawsGpu, commands, outSlots, views, compactCommands, counts, segmentsGpu, new GpuCullPushConstants
        {
            CameraShadowDist = new Vector4(cameraPosition, shadowDistance),
            DrawCount = (uint)drawCount,
            ViewCount = (uint)viewCount,
            MemberCount = (uint)memberCount,
            SegmentCount = compact ? (uint)segments.Count : 0,
            ViewDistanceSq = viewDistanceModifier * viewDistanceModifier,
            CascadeMinCasterRadius = cascadeMinCasterRadius,
        }, (uint)resident.SlotCount);

        statsRecording = false;
        if (statsSubmission == 0 && ++statsFramesSince >= StatsInterval)
        {
            statsFramesSince = 0;
            int commandCount = viewCount * drawCount;
            EnsureStatsCapacity(commandCount);
            native.CopyForReadback(commands, 0, statsBuffer, (ulong)(commandCount * CommandSize));
            statsSubmission = backend.Context.CurrentSubmission; // the id this frame's submit gets
            statsRanges.Clear();
            statsRecording = true;
        }
    }

    private void EnsureStatsCapacity(int commandCount)
    {
        if (commandCount <= statsCapacity)
            return;
        ReleaseStatsBuffer();
        statsCapacity = Math.Max(commandCount, statsCapacity * 2);
        var info = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = (ulong)statsCapacity * CommandSize,
            Usage = BufferUsageFlags.TransferDstBit,
            SharingMode = SharingMode.Exclusive,
        };
        var allocInfo = new VmaAllocationCreateInfo
        {
            flags = VmaAllocationCreateFlagBits.VmaAllocationCreateMappedBit,
            usage = VmaMemoryUsage.GpuToCpu,
            requiredFlags = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
        };
        Silk.NET.Vulkan.Buffer created;
        VmaAllocation allocation;
        VmaAllocationInfo allocationInfo;
        VulkanContext.Check(Vma.CreateBuffer(backend.Context.Allocator, &info, &allocInfo, &created, &allocation, &allocationInfo), "vmaCreateBuffer (gpu cull stats)");
        statsBuffer = created;
        statsMemory = allocation;
        statsMapped = (IndirectCommand*)allocationInfo.pMappedData;
    }

    private void ReleaseStatsBuffer()
    {
        if (statsBuffer.Handle == 0)
            return;
        var allocator = backend.Context.Allocator;
        var b = statsBuffer;
        var m = statsMemory;
        backend.Context.DestroyLater(() => Vma.DestroyBuffer(allocator, b, m));
        statsBuffer = default;
        statsMapped = null;
        statsCapacity = 0;
    }

    // sums the copied commands of the draw ranges that frame drew, once its submission completed
    private void ResolveStats()
    {
        if (statsSubmission == 0 || backend.Context.CompletedSubmission < statsSubmission)
            return;
        statsSubmission = 0;
        int batches = 0;
        long instances = 0, indices = 0;
        foreach (var (view, firstDraw, count, rangeDrawCount) in statsRanges)
        {
            var cmd = statsMapped + view * rangeDrawCount + firstDraw;
            for (int i = 0; i < count; ++i)
            {
                uint n = cmd[i].InstanceCount;
                if (n == 0)
                    continue;
                batches++;
                instances += n;
                indices += (long)cmd[i].IndexCount * n;
            }
        }
        StatsBatches = batches;
        StatsInstancingSaved = (int)(instances - batches);
        StatsIndices = indices;
    }

    /// <summary>Draws a view's opaque or transparent groups with the given pass (after <see cref="Dispatch"/>).</summary>
    public void Draw(EngineCommandList cl, ShaderPassType passType, int view, bool transparent)
    {
        if (view >= viewCount || drawCount == 0)
            return;
        var passRuns = GetRuns(passType, transparent);
        if (passRuns.Count == 0)
            return;

        var native = (VulkanCommandList)cl.Native;
        cl.SetPersistentBuffer(ShaderUniforms.InstancingModels, resident.Models);
        cl.SetPersistentBuffer(ShaderUniforms.InstancingInverseModels, resident.InverseModels);
        cl.SetPersistentBuffer(ShaderUniforms.InstancingObjectIndices, resident.ObjectIndices);
        cl.SetPersistentBuffer(ShaderUniforms.InstancingDrawData, resident.DrawData);
        cl.SetPersistentBuffer(ShaderUniforms.InstancingMaterialIndex, resident.MaterialIndices);
        cl.SetPersistentBuffer(ShaderUniforms.InstanceSlots, outSlots);

        IShaderPass? lastPass = null;
        global::TheEngine.Resources.Pipeline? lastPipeline = null;
        Material? lastMaterial = null;
        foreach (var run in passRuns)
        {
            if (statsRecording)
                statsRanges.Add((view, run.FirstDraw, run.Count, drawCount));
            bool materialData = ((VulkanShaderPass)run.Pass).HasMaterialData;
            if (!ReferenceEquals(run.Pass, lastPass) || (materialData && !ReferenceEquals(run.Material, lastMaterial)))
            {
                if (lastPass is VulkanShaderPass profiledPass && !ReferenceEquals(run.Pass, lastPass))
                    cl.GpuProfileMarker(profiledPass.ShaderName);
                cl.SetMaterial(run.Material, run.Pass);
                lastPass = run.Pass;
                lastPipeline = run.Material.Pipeline;
            }
            else if (!ReferenceEquals(run.Material.Pipeline, lastPipeline))
            {
                cl.SetPipeline(run.Material, run.Pass);
                lastPipeline = run.Material.Pipeline;
            }
            lastMaterial = run.Material;
            if (compact && run.SegmentCount > 0)
            {
                for (int s = run.FirstSegment; s < run.FirstSegment + run.SegmentCount; ++s)
                {
                    var (segStart, segEnd) = segments[s];
                    native.DrawPooledIndexedIndirectCount(compactCommands, (ulong)((view * drawCount + segStart) * CommandSize),
                        counts, (ulong)((view * segments.Count + s) * sizeof(uint)), (uint)(segEnd - segStart), run.IndexType);
                }
            }
            else
                native.DrawPooledIndexedIndirect(commands, (ulong)((view * drawCount + run.FirstDraw) * CommandSize), (uint)run.Count, run.IndexType);
        }
        if (lastPass is VulkanShaderPass lastProfiledPass)
            cl.GpuProfileMarker(lastProfiledPass.ShaderName);
        cl.ClearPersistentBuffers();
    }

    private static void WritePlanes(Span<Vector4> dst, in Matrix viewProjection)
    {
        var frustum = new BoundingFrustum(viewProjection);
        for (int p = 0; p < 6; ++p)
        {
            var plane = frustum.GetPlane(p);
            dst[p] = new Vector4(plane.Normal, plane.D);
        }
    }

    private int JoinGroup(int slot, ulong sortKey, ref MeshRenderer renderer)
    {
        var key = (sortKey, renderer.MaterialHandle.Handle);
        if (!groupByKey.TryGetValue(key, out int group))
        {
            var g = new Group
            {
                SortKey = sortKey,
                Material = renderer.MaterialHandle,
                Mesh = renderer.MeshHandle,
                SubMesh = renderer.SubMeshId,
                Opaque = renderer.Opaque,
                DrawIndex = -1,
                InUse = true,
            };
            if (freeGroups.Count > 0)
            {
                group = freeGroups.Pop();
                groups[group] = g;
            }
            else
            {
                if (groupCount == groups.Length)
                    Array.Resize(ref groups, groupCount * 2);
                group = groupCount++;
                groups[group] = g;
            }
            groupByKey[key] = group;
        }
        groups.AsSpan(0, groupCount)[group].Members++;
        layoutDirty = true; // capacities (and so every group's first slot) changed
        slotGroup[slot] = group;
        return group;
    }

    private void LeaveGroup(int slot)
    {
        int group = slotGroup[slot];
        slotGroup[slot] = -1;
        var span = groups.AsSpan(0, groupCount);
        ref var g = ref span[group];
        layoutDirty = true;
        if (--g.Members > 0)
            return;
        groupByKey.Remove((g.SortKey, g.Material.Handle));
        g = default;
        g.DrawIndex = -1;
        freeGroups.Push(group);
    }

    private void RebuildLayout()
    {
        layoutDirty = false;
        runs.Clear();
        segmentsValid = false;

        var order = new List<int>();
        for (int g = 0; g < groupCount; ++g)
            if (groups[g].InUse && groups[g].Members > 0)
                order.Add(g);
        order.Sort((a, b) =>
        {
            var ga = groups[a];
            var gb = groups[b];
            if (ga.Opaque != gb.Opaque)
                return ga.Opaque ? -1 : 1;
            int c = ga.SortKey.CompareTo(gb.SortKey);
            return c != 0 ? c : ga.Material.Handle.CompareTo(gb.Material.Handle);
        });

        drawCount = order.Count;
        if (drawGroup.Length < drawCount)
        {
            int size = Math.Max(drawCount, drawGroup.Length * 2);
            drawGroup = new int[size];
            drawParams = new DrawGpu[size];
            drawIndexType = new VkIndexType[size];
            drawVertices = new IVulkanBuffer?[size];
            drawIndices = new IVulkanBuffer?[size];
        }

        var span = groups.AsSpan(0, groupCount);
        for (int g = 0; g < span.Length; ++g)
            span[g].DrawIndex = -1;
        uint first = 0;
        opaqueDrawCount = 0;
        for (int d = 0; d < drawCount; ++d)
        {
            int g = order[d];
            drawGroup[d] = g;
            span[g].DrawIndex = d;
            drawParams[d].First = first;
            first += (uint)span[g].Members;
            if (span[g].Opaque)
                opaqueDrawCount++;
        }
        memberCount = (int)first;

        var groupTable = new GroupGpu[Math.Max(1, groupCount)];
        for (int g = 0; g < groupCount; ++g)
        {
            int d = span[g].DrawIndex;
            groupTable[g] = d < 0 ? new GroupGpu { DrawIndex = uint.MaxValue } : new GroupGpu { DrawIndex = (uint)d, First = drawParams[d].First };
        }
        groupsGpu.WriteRange(0, groupTable);

        RefreshDrawParams(onlyIfChanged: false);
    }

    private void RefreshDrawParams(bool onlyIfChanged)
    {
        bool changed = !onlyIfChanged;
        bool indexTypeChanged = false;
        var meshManager = engine.meshManager;
        for (int d = 0; d < drawCount; ++d)
        {
            var g = groups[drawGroup[d]];
            var mesh = meshManager.GetMeshByHandle(g.Mesh);
            var vertices = mesh?.VerticesBuffer as IVulkanBuffer;
            var indices = mesh?.IndicesBuffer as IVulkanBuffer;
            DrawGpu p = drawParams[d];
            VkIndexType indexType = VkIndexType.Uint16;
            if (mesh == null || vertices == null || indices == null || g.SubMesh >= mesh.SubmeshCount)
            {
                p.IndexCount = 0;
                p.FirstIndex = 0;
                p.VertexOffset = 0;
            }
            else
            {
                indexType = mesh.IndexType;
                int indexSize = indexType == VkIndexType.Uint16 ? 2 : 4;
                p.IndexCount = (uint)mesh.IndexCount(g.SubMesh);
                p.FirstIndex = (uint)(indices.Offset / indexSize + mesh.IndexStart(g.SubMesh));
                p.VertexOffset = checked((int)(vertices.Offset / Unsafe.SizeOf<UniversalVertex>()));
            }
            if (p.IndexCount != drawParams[d].IndexCount || p.FirstIndex != drawParams[d].FirstIndex || p.VertexOffset != drawParams[d].VertexOffset)
                changed = true;
            if (indexType != drawIndexType[d])
                indexTypeChanged = true;
            drawParams[d] = p;
            drawIndexType[d] = indexType;
            drawVertices[d] = vertices;
            drawIndices[d] = indices;
        }
        if (indexTypeChanged)
        {
            runs.Clear();
            segmentsValid = false;
        }
        if (changed && drawCount > 0)
            drawsGpu.WriteRange(0, drawParams.AsSpan(0, drawCount));
    }

    private List<Run> GetRuns(ShaderPassType passType, bool transparent)
    {
        if (runs.TryGetValue((passType, transparent), out var list))
            return list;
        list = new List<Run>();
        int start = transparent ? opaqueDrawCount : 0;
        int end = transparent ? drawCount : opaqueDrawCount;
        var materials = engine.materialManager;
        int runStart = -1;
        Material? runMaterial = null;
        IShaderPass? runPass = null;
        VkIndexType runIndexType = default;
        for (int d = start; d <= end; ++d)
        {
            Material? material = null;
            IShaderPass? pass = null;
            if (d < end)
            {
                material = materials.GetMaterialByHandle(groups[drawGroup[d]].Material);
                pass = material.GetShaderPass(passType);
            }
            bool continues = runStart >= 0 && pass != null &&
                             ReferenceEquals(pass, runPass) &&
                             ReferenceEquals(material!.Pipeline, runMaterial!.Pipeline) &&
                             drawIndexType[d] == runIndexType &&
                             (!((VulkanShaderPass)pass).HasMaterialData || ReferenceEquals(material, runMaterial));
            if (continues)
                continue;
            if (runStart >= 0)
                list.Add(new Run(runStart, d - runStart, runMaterial!, runPass!, runIndexType));
            runStart = -1;
            if (pass != null)
            {
                runStart = d;
                runMaterial = material;
                runPass = pass;
                runIndexType = drawIndexType[d];
            }
        }
        runs[(passType, transparent)] = list;
        return list;
    }

    // Splits the draws at every run boundary of every pass (and at opaque/transparent), maps each run
    // to its segments and uploads the segment table for the compaction dispatch.
    private void BuildSegments()
    {
        segmentsValid = true;
        segments.Clear();
        var boundaries = new SortedSet<int> { 0, opaqueDrawCount, drawCount };
        var passes = new[] { GetRuns(ShaderPassType.Depth, false), GetRuns(ShaderPassType.Forward, false), GetRuns(ShaderPassType.Forward, true) };
        foreach (var list in passes)
            foreach (var run in list)
            {
                boundaries.Add(run.FirstDraw);
                boundaries.Add(run.FirstDraw + run.Count);
            }
        var segmentAt = new Dictionary<int, int>();
        int previous = -1;
        foreach (int b in boundaries)
        {
            if (previous >= 0 && b > previous)
            {
                segmentAt[previous] = segments.Count;
                segments.Add((previous, b));
            }
            previous = b;
        }
        foreach (var list in passes)
            foreach (var run in list)
            {
                run.FirstSegment = segmentAt[run.FirstDraw];
                int s = run.FirstSegment;
                while (s < segments.Count && segments[s].end <= run.FirstDraw + run.Count)
                    s++;
                run.SegmentCount = s - run.FirstSegment;
            }
        if (segments.Count > 0)
        {
            var table = new ulong[segments.Count];
            for (int i = 0; i < table.Length; ++i)
                table[i] = (uint)segments[i].start | ((ulong)(uint)segments[i].end << 32);
            segmentsGpu.WriteRange(0, table);
        }
    }

    private void MarkCullDirty(int slot)
    {
        if (cullDirty[slot])
            return;
        cullDirty[slot] = true;
        cullDirtySlots.Add(slot);
    }

    private void GrowSlots(int capacity)
    {
        int old = cull.Length;
        Array.Resize(ref cull, capacity);
        Array.Resize(ref slotGroup, capacity);
        Array.Resize(ref seenFrame, capacity);
        Array.Resize(ref activeIndex, capacity);
        Array.Resize(ref cullDirty, capacity);
        Array.Resize(ref slotMaterial, capacity);
        Array.Resize(ref slotMaterialIndex, capacity);
        Array.Fill(slotGroup, -1, old, capacity - old);
        Array.Fill(activeIndex, -1, old, capacity - old);
    }

    public void Dispose()
    {
        culls.Dispose();
        groupsGpu.Dispose();
        drawsGpu.Dispose();
        commands.Dispose();
        compactCommands.Dispose();
        counts.Dispose();
        segmentsGpu.Dispose();
        outSlots.Dispose();
        ReleaseStatsBuffer();
    }
}
