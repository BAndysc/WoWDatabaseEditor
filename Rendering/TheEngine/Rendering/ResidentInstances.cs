using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using TheEngine.Components;
using TheEngine.ECS;
using TheEngine.Vulkan;
using TheMaths;

namespace TheEngine.Rendering;

/// <summary>
/// GPU-resident per-instance data of the object stage: every mesh renderer that gets drawn owns a
/// slot in five device-local arrays (model, inverse model, draw data, material index, object index)
/// that persist across frames. Each frame the stage only checks the renderers it collects against a
/// CPU mirror and uploads the slots whose data changed (static world geometry: none), and draws index
/// the arrays through a per-frame slot list (instanceSlots[gl_InstanceIndex] in the shaders) instead
/// of re-uploading every visible object's transforms.
///
/// A renderer remembers its slot in <see cref="MeshRenderer.ResidentSlot"/>, but the slot is trusted
/// only while its recorded owner is still the same entity + renderer index: a struct that was copied
/// or moved within its array just gets a new slot. Slots not used for a while, or whose entity is
/// gone, are freed by a periodic sweep (so nothing has to report removals), and a freed slot is
/// reused only once the GPU finished every frame that may still read it. Render-thread only.
/// </summary>
internal sealed class ResidentInstances : IDisposable
{
    private const int InitialCapacity = 4096;
    // a slot unused for this many frames is freed (its renderer gets a new one if it shows up again)
    private const int UnusedFramesBeforeFree = 600;
    private const int SweepInterval = 256;

    private readonly Engine engine;
    private readonly VulkanRenderBackend backend;

    public readonly VulkanResidentArray<Matrix> Models;
    public readonly VulkanResidentArray<Matrix> InverseModels;
    public readonly VulkanResidentArray<Int4> DrawData;
    public readonly VulkanResidentArray<int> MaterialIndices;
    public readonly VulkanResidentArray<uint> ObjectIndices;

    // CPU mirror of what the GPU arrays hold (or will, once this frame's uploads ran), by slot
    private Matrix[] models = new Matrix[InitialCapacity];
    private Matrix[] inverseModels = new Matrix[InitialCapacity];
    private Int4[] drawData = new Int4[InitialCapacity];
    private int[] materialIndices = new int[InitialCapacity];
    private Entity[] owner = new Entity[InitialCapacity];
    private int[] ownerRenderer = new int[InitialCapacity];
    private int[] lastUsedFrame = new int[InitialCapacity];
    private bool[] dirty = new bool[InitialCapacity];

    private int highWater; // slots [0, highWater) have been handed out at least once
    private readonly Stack<int> free = new();
    private readonly List<(int slot, ulong submission)> pendingFree = new();
    private readonly List<int> dirtySlots = new();
    private int frame;

    // upload scratch
    private Matrix[] packedMatrices = new Matrix[256];
    private Int4[] packedInt4 = new Int4[256];
    private int[] packedInts = new int[256];
    private uint[] packedUints = new uint[256];

    public ResidentInstances(Engine engine, VulkanRenderBackend backend)
    {
        this.engine = engine;
        this.backend = backend;
        Models = new VulkanResidentArray<Matrix>(backend, InitialCapacity, "resident models");
        InverseModels = new VulkanResidentArray<Matrix>(backend, InitialCapacity, "resident inverse models");
        DrawData = new VulkanResidentArray<Int4>(backend, InitialCapacity, "resident draw data");
        MaterialIndices = new VulkanResidentArray<int>(backend, InitialCapacity, "resident material indices");
        ObjectIndices = new VulkanResidentArray<uint>(backend, InitialCapacity, "resident object indices");
    }

    /// <summary>Slots [0, SlotCount) may appear in picking results (object index = slot + 1).</summary>
    public int SlotCount => highWater;

    public Entity OwnerOf(int slot) => (uint)slot < (uint)highWater ? owner[slot] : Entity.Empty;

    public void BeginFrame()
    {
        frame++;
        if (pendingFree.Count > 0)
        {
            var completed = backend.Context.CompletedSubmission;
            for (int i = pendingFree.Count - 1; i >= 0; --i)
            {
                if (pendingFree[i].submission > completed)
                    continue;
                free.Push(pendingFree[i].slot);
                pendingFree.RemoveAt(i);
            }
        }
        if (frame % SweepInterval == 0)
            Sweep();
    }

    /// <summary>Returns the renderer's slot (assigning one if needed) and queues an upload if its data changed.</summary>
    public int Ensure(ref MeshRenderer renderer, Entity entity, int rendererIndex, in LocalToWorld localToWorld, int materialIndex)
    {
        int slot = renderer.ResidentSlot - 1;
        if ((uint)slot >= (uint)highWater || owner[slot] != entity || ownerRenderer[slot] != rendererIndex)
        {
            slot = Allocate(entity, rendererIndex);
            renderer.ResidentSlot = slot + 1;
        }
        else if (lastUsedFrame[slot] == frame)
            return slot; // already checked this frame (the camera set and the shadow casters share slots)

        lastUsedFrame[slot] = frame;
        var instanceData = renderer.InstanceData ?? new Int4(-1, -1, -1, -1);
        var matrix = localToWorld.Matrix;
        if (dirty[slot]
            || !BytesEqual(in models[slot], in matrix)
            || drawData[slot] != instanceData
            || materialIndices[slot] != materialIndex)
        {
            models[slot] = matrix;
            inverseModels[slot] = localToWorld.Inverse;
            drawData[slot] = instanceData;
            materialIndices[slot] = materialIndex;
            MarkDirty(slot);
        }
        return slot;
    }

    /// <summary>Whether <paramref name="slot"/> is still owned by this entity's renderer at <paramref name="rendererIndex"/>.</summary>
    public bool Owns(int slot, Entity entity, int rendererIndex)
        => (uint)slot < (uint)highWater && owner[slot] == entity && ownerRenderer[slot] == rendererIndex;

    /// <summary>
    /// <see cref="Ensure"/> for a renderer that already owns <paramref name="slot"/> (see <see cref="Owns"/>):
    /// compares and records its data, appending the slot to <paramref name="dirtyOut"/> if it changed.
    /// Allocates nothing, so it may run on several threads at once for distinct slots; the caller hands
    /// the dirty lists to <see cref="AddDirty"/> afterwards.
    /// </summary>
    public void UpdateOwned(int slot, in LocalToWorld localToWorld, in Int4? instanceData, int materialIndex, List<int> dirtyOut)
    {
        lastUsedFrame[slot] = frame;
        var data = instanceData ?? new Int4(-1, -1, -1, -1);
        var matrix = localToWorld.Matrix;
        if (BytesEqual(in models[slot], in matrix) && drawData[slot] == data && materialIndices[slot] == materialIndex)
            return;
        models[slot] = matrix;
        inverseModels[slot] = localToWorld.Inverse;
        drawData[slot] = data;
        materialIndices[slot] = materialIndex;
        if (dirty[slot])
            return; // already queued; the upload reads the values just written
        dirty[slot] = true;
        dirtyOut.Add(slot);
    }

    /// <summary>Takes the slots <see cref="UpdateOwned"/> marked dirty (render thread).</summary>
    public void AddDirty(List<int> slots)
    {
        dirtySlots.AddRange(slots);
        slots.Clear();
    }

    /// <summary>Queues this frame's changed slots for upload (before any draw uses them).</summary>
    public void Flush()
    {
        // capacity first: a grow must happen before draws are recorded with these arrays (the
        // descriptor cache is invalidated anyway, but the earlier draws keep the old buffer)
        int needed = highWater;
        Models.EnsureCapacity(needed);
        InverseModels.EnsureCapacity(needed);
        DrawData.EnsureCapacity(needed);
        MaterialIndices.EnsureCapacity(needed);
        ObjectIndices.EnsureCapacity(needed);

        int count = dirtySlots.Count;
        if (count == 0)
            return;
        var slots = CollectionsMarshal.AsSpan(dirtySlots);
        slots.Sort(); // ascending, so consecutive slots merge into one copy region
        if (packedMatrices.Length < count)
        {
            int size = Math.Max(count, packedMatrices.Length * 2);
            packedMatrices = new Matrix[size];
            packedInt4 = new Int4[size];
            packedInts = new int[size];
            packedUints = new uint[size];
        }

        for (int i = 0; i < count; ++i)
            packedMatrices[i] = models[slots[i]];
        Models.WriteScattered(slots, packedMatrices.AsSpan(0, count));
        for (int i = 0; i < count; ++i)
            packedMatrices[i] = inverseModels[slots[i]];
        InverseModels.WriteScattered(slots, packedMatrices.AsSpan(0, count));
        for (int i = 0; i < count; ++i)
            packedInt4[i] = drawData[slots[i]];
        DrawData.WriteScattered(slots, packedInt4.AsSpan(0, count));
        for (int i = 0; i < count; ++i)
            packedInts[i] = materialIndices[slots[i]];
        MaterialIndices.WriteScattered(slots, packedInts.AsSpan(0, count));
        for (int i = 0; i < count; ++i)
            packedUints[i] = (uint)slots[i] + 1; // the picking id (0 = nothing)
        ObjectIndices.WriteScattered(slots, packedUints.AsSpan(0, count));

        for (int i = 0; i < count; ++i)
            dirty[slots[i]] = false;
        dirtySlots.Clear();
    }

    private int Allocate(Entity entity, int rendererIndex)
    {
        int slot;
        if (free.Count > 0)
            slot = free.Pop();
        else
        {
            slot = highWater++;
            if (slot >= models.Length)
                GrowMirror(models.Length * 2);
        }
        owner[slot] = entity;
        ownerRenderer[slot] = rendererIndex;
        lastUsedFrame[slot] = frame - 1; // not checked yet this frame
        MarkDirty(slot);
        return slot;
    }

    private void MarkDirty(int slot)
    {
        if (dirty[slot])
            return;
        dirty[slot] = true;
        dirtySlots.Add(slot);
    }

    private void Sweep()
    {
        var entityManager = engine.entityManager;
        var submission = backend.Context.CurrentSubmission;
        for (int slot = 0; slot < highWater; ++slot)
        {
            var o = owner[slot];
            if (o == Entity.Empty)
                continue;
            if (frame - lastUsedFrame[slot] < UnusedFramesBeforeFree && entityManager.Exist(o))
                continue;
            owner[slot] = Entity.Empty;
            // a frame recorded before this one may still draw it: reuse only after the GPU is past it
            pendingFree.Add((slot, submission));
        }
    }

    private void GrowMirror(int capacity)
    {
        Array.Resize(ref models, capacity);
        Array.Resize(ref inverseModels, capacity);
        Array.Resize(ref drawData, capacity);
        Array.Resize(ref materialIndices, capacity);
        Array.Resize(ref owner, capacity);
        Array.Resize(ref ownerRenderer, capacity);
        Array.Resize(ref lastUsedFrame, capacity);
        Array.Resize(ref dirty, capacity);
    }

    private static bool BytesEqual<T>(in T a, in T b) where T : unmanaged
        => MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in a), 1))
            .SequenceEqual(MemoryMarshal.AsBytes(MemoryMarshal.CreateReadOnlySpan(ref Unsafe.AsRef(in b), 1)));

    public void Dispose()
    {
        Models.Dispose();
        InverseModels.Dispose();
        DrawData.Dispose();
        MaterialIndices.Dispose();
        ObjectIndices.Dispose();
    }
}
