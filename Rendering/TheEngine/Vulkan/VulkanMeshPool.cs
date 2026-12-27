using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using TheEngine.Resources;
using VMASharp;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace TheEngine.Vulkan;

/// <summary>
/// One large device-local buffer that every mesh's vertex (or index) data is sub-allocated from, so
/// consecutive draws of different meshes share one bound vertex/index buffer: a draw only selects
/// its range through vertexOffset/firstIndex instead of rebinding buffers per mesh (and, later,
/// indirect draws can address any mesh).
///
/// Ranges are first-fit from an offset-sorted free list (merged on free) or bumped from the end; a
/// freed range is reused only after the GPU finished the last submission that drew from it. When the
/// buffer is full it doubles: the GPU copies the old buffer into the new one, queued after every
/// upload already queued into the old one (the upload list is ordered), and the old buffer is
/// destroyed once the submission carrying that copy completed - command buffers recorded before the
/// grow keep reading the old buffer meanwhile. All of it is under one lock: meshes are created and
/// updated from content-loading worker threads too.
/// </summary>
internal sealed unsafe class VulkanMeshPool : IDisposable
{
    private readonly VulkanRenderBackend backend;
    private readonly VulkanContext ctx;
    private readonly BufferUsageFlags usage;
    private readonly string name;
    // allocation unit: offsets are multiples of it (vertex stride for vertices, so offset / stride is
    // a whole base vertex; 4 for indices, so the offset is a whole first index for 16- and 32-bit)
    public readonly int Granularity;

    private readonly object gate = new();
    private ulong bufferHandle;
    private VmaAllocation allocation;
    private long capacity;
    private long top;
    // the ranges below the top which nobody uses any more (some maybe still the GPU)
    private long freed;
    private readonly List<(long offset, long size)> free = new();
    private readonly List<(ulong submission, long offset, long size)> pendingFree = new();
    private bool disposed;
    // the bigger buffer, made in the background when the current one is getting full: hundreds of megabytes take
    // a tenth of a second to get
    private Task<(VkBuffer buffer, VmaAllocation memory)>? nextBuffer;
    // what is left when the bigger buffer is started
    private const double GetsFullAt = 0.75;
    private const long GetsFullWithin = 64L << 20;
    // the freed ranges can be too small for what comes: with less than this at the end they don't count
    private const long GetsFullAtTheEndWithin = 16L << 20;
    // with this much more room than that the bigger buffer was made for nothing
    private const long EnoughRoom = 2 * GetsFullWithin;
    // doubles up to this, from there on it grows by this much: a doubled buffer is mostly empty, and while it
    // is copied there are both
    private const long MaxGrowth = 256L << 20;

    public VulkanMeshPool(VulkanRenderBackend backend, VulkanContext ctx, BufferUsageFlags usage, int granularity, long initialBytes, string name)
    {
        this.backend = backend;
        this.ctx = ctx;
        this.usage = usage | BufferUsageFlags.TransferDstBit | BufferUsageFlags.TransferSrcBit;
        this.name = name;
        Granularity = granularity;
        var (buffer, memory) = CreateBuffer(RoundUp(initialBytes));
        bufferHandle = buffer.Handle;
        allocation = memory;
        capacity = RoundUp(initialBytes);
    }

    /// <summary>The current backing buffer (changes when the pool grows).</summary>
    public VkBuffer Buffer => new(Volatile.Read(ref bufferHandle));

    public long CapacityBytes => capacity;

    private long NextCapacity => RoundUp(capacity + Math.Min(capacity, MaxGrowth));

    private bool GetsFull => top > capacity * GetsFullAt &&
                             (capacity - top + freed < GetsFullWithin || capacity - top < GetsFullAtTheEndWithin);

    private bool HasEnoughRoom => capacity - top >= GetsFullWithin && capacity - top + freed >= EnoughRoom;

    private long RoundUp(long bytes) => (Math.Max(bytes, 1) + Granularity - 1) / Granularity * Granularity;

    public long Allocate(long bytes)
    {
        bytes = RoundUp(bytes);
        lock (gate)
        {
            ReclaimCompleted();
            if (nextBuffer is { IsCompletedSuccessfully: true } unused && HasEnoughRoom)
            {
                nextBuffer = null;
                DestroyWhenMade(unused, NextCapacity);
            }
            for (int i = 0; i < free.Count; ++i)
            {
                var (offset, size) = free[i];
                if (size < bytes)
                    continue;
                if (size == bytes)
                    free.RemoveAt(i);
                else
                    free[i] = (offset + bytes, size - bytes);
                freed -= bytes;
                return offset;
            }
            if (top + bytes > capacity)
                Grow(top + bytes);
            long result = top;
            top += bytes;
            if (nextBuffer == null && GetsFull)
            {
                long next = NextCapacity;
                nextBuffer = Task.Run(() => CreateBuffer(next));
            }
            return result;
        }
    }

    /// <summary>Returns a range once the GPU completed <paramref name="lastUseSubmission"/> (the last
    /// submission that may read it; 0 = never drawn).</summary>
    public void Free(long offset, long bytes, ulong lastUseSubmission)
    {
        bytes = RoundUp(bytes);
        lock (gate)
        {
            if (disposed)
                return;
            pendingFree.Add((lastUseSubmission, offset, bytes));
            freed += bytes;
        }
    }

    /// <summary>Queues a GPU write of <paramref name="data"/> at <paramref name="offset"/>, into whichever
    /// buffer is current (under the lock, so it can't race a grow's copy).</summary>
    public void Upload(long offset, ReadOnlySpan<byte> data)
    {
        lock (gate)
            backend.UploadToDeviceLocal(Buffer, (ulong)offset, data);
    }

    private void ReclaimCompleted()
    {
        if (pendingFree.Count == 0)
            return;
        var completed = ctx.CompletedSubmission;
        for (int i = pendingFree.Count - 1; i >= 0; --i)
        {
            var (submission, offset, size) = pendingFree[i];
            if (submission > completed)
                continue;
            pendingFree.RemoveAt(i);
            InsertFree(offset, size);
        }
    }

    private void InsertFree(long offset, long size)
    {
        // the range at the end of the used part just lowers the bump pointer
        if (offset + size == top)
        {
            long oldTop = top;
            top = offset;
            // and that may expose a free range ending at the new top
            if (free.Count > 0 && free[^1].offset + free[^1].size == top)
            {
                top = free[^1].offset;
                free.RemoveAt(free.Count - 1);
            }
            freed -= oldTop - top;
            return;
        }

        int lo = 0, hi = free.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) / 2;
            if (free[mid].offset < offset)
                lo = mid + 1;
            else
                hi = mid;
        }
        bool mergePrev = lo > 0 && free[lo - 1].offset + free[lo - 1].size == offset;
        bool mergeNext = lo < free.Count && offset + size == free[lo].offset;
        if (mergePrev && mergeNext)
        {
            free[lo - 1] = (free[lo - 1].offset, free[lo - 1].size + size + free[lo].size);
            free.RemoveAt(lo);
        }
        else if (mergePrev)
            free[lo - 1] = (free[lo - 1].offset, free[lo - 1].size + size);
        else if (mergeNext)
            free[lo] = (offset, size + free[lo].size);
        else
            free.Insert(lo, (offset, size));
    }

    private void Grow(long neededBytes)
    {
        long nextCapacity = NextCapacity;
        long newCapacity = RoundUp(Math.Max(neededBytes, nextCapacity));
        var oldBuffer = Buffer;
        var oldMemory = allocation;
        long oldBytes = capacity;

        var next = nextBuffer;
        nextBuffer = null;
        if (next != null && newCapacity != nextCapacity)
        {
            DestroyWhenMade(next, nextCapacity); // too small for what is needed
            next = null;
        }
        var (buffer, memory) = next?.GetAwaiter().GetResult() ?? CreateBuffer(newCapacity);
        var allocator = ctx.Allocator;
        long oldCapacity = capacity;
        var tracker = backend;
        Action release = () =>
        {
            Vma.DestroyBuffer(allocator, oldBuffer, oldMemory);
            Interlocked.Add(ref tracker.TotalBufferBytesTracker, -oldCapacity);
        };
        if (top > 0)
            backend.EnqueueBufferCopy(oldBuffer, 0, buffer, 0, (ulong)top, release);
        else
            ctx.DestroyLater(release);
        allocation = memory;
        capacity = newCapacity;
        Volatile.Write(ref bufferHandle, buffer.Handle);
        Console.WriteLine($"[{name}] grew {oldBytes / (1024 * 1024)} -> {newCapacity / (1024 * 1024)} MB");
    }

    private (VkBuffer buffer, VmaAllocation memory) CreateBuffer(long bytes)
    {
        var info = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = (ulong)bytes,
            Usage = usage,
            SharingMode = SharingMode.Exclusive,
        };
        var allocInfo = new VmaAllocationCreateInfo
        {
            usage = VmaMemoryUsage.GpuOnly,
            requiredFlags = MemoryPropertyFlags.DeviceLocalBit,
        };
        VkBuffer buffer;
        VmaAllocation memory;
        VmaAllocationInfo allocationInfo;
        VulkanContext.Check(Vma.CreateBuffer(ctx.Allocator, &info, &allocInfo, &buffer, &memory, &allocationInfo), "vmaCreateBuffer (" + name + ")");
        Interlocked.Add(ref backend.TotalBufferBytesTracker, bytes);
        return (buffer, memory);
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed)
                return;
            disposed = true;
            var allocator = ctx.Allocator;
            var buffer = Buffer;
            var memory = allocation;
            ctx.DestroyLater(() => Vma.DestroyBuffer(allocator, buffer, memory));
            if (nextBuffer != null)
                DestroyWhenMade(nextBuffer, NextCapacity);
            nextBuffer = null;
        }
    }

    private void DestroyWhenMade(Task<(VkBuffer buffer, VmaAllocation memory)> unused, long bytes)
    {
        var (buffer, memory) = unused.GetAwaiter().GetResult();
        Vma.DestroyBuffer(ctx.Allocator, buffer, memory);
        Interlocked.Add(ref backend.TotalBufferBytesTracker, -bytes);
    }
}

/// <summary>
/// A mesh vertex/index buffer living in a <see cref="VulkanMeshPool"/> range. Same orphaning
/// semantics as <see cref="VulkanBuffer{T}"/>: an update that does not fit, or whose range an
/// in-flight frame may still read, moves to a fresh range (the old one is freed once the GPU is done
/// with it), so draws recorded before the update keep their data.
/// </summary>
internal sealed class VulkanPooledBuffer<T> : INativeBuffer<T>, IVulkanBuffer where T : unmanaged
{
    private readonly VulkanMeshPool pool;
    private readonly VulkanContext ctx;
    private long offset;
    private long capacity;
    private ulong lastUseSubmission;
    private bool disposed;

    public BufferTypeEnum BufferType { get; }
    public int Length { get; private set; }

    public VkBuffer Buffer => pool.Buffer;
    public long Offset => offset;
    public long SizeInBytes => capacity;

    internal VulkanPooledBuffer(VulkanMeshPool pool, VulkanContext ctx, BufferTypeEnum bufferType, long initialBytes)
    {
        this.pool = pool;
        this.ctx = ctx;
        BufferType = bufferType;
        capacity = Math.Max(initialBytes, pool.Granularity);
        offset = pool.Allocate(capacity);
        Interlocked.Increment(ref MeshGeometry.Version);
    }

    public void MarkUsed() => lastUseSubmission = ctx.CurrentSubmission;

    public void UpdateBuffer(ReadOnlySpan<T> newData)
    {
        if (disposed)
            throw new ObjectDisposedException(nameof(VulkanPooledBuffer<T>));
        long bytes = (long)newData.Length * Unsafe.SizeOf<T>();
        if (bytes > capacity || lastUseSubmission > ctx.CompletedSubmission)
        {
            pool.Free(offset, capacity, lastUseSubmission);
            // grow geometrically on resize so a mesh rebuilt bigger each time doesn't reallocate per update
            capacity = bytes > capacity ? Math.Max(bytes, capacity + capacity / 2) : capacity;
            capacity = Math.Max(capacity, pool.Granularity);
            offset = pool.Allocate(capacity);
            lastUseSubmission = 0;
        }
        pool.Upload(offset, MemoryMarshal.AsBytes(newData));
        Length = newData.Length;
        // a moved range or new contents (index counts) change the GPU-driven draw table
        Interlocked.Increment(ref MeshGeometry.Version);
    }

    public void UpdateBuffer(ref T newData)
        => UpdateBuffer(MemoryMarshal.CreateReadOnlySpan(ref newData, 1));

    public void Activate(int slot)
    {
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        pool.Free(offset, capacity, lastUseSubmission);
        GC.SuppressFinalize(this);
    }

    ~VulkanPooledBuffer()
    {
        // a leaked mesh buffer returns its range (Free only takes the pool lock)
        if (!disposed)
        {
            disposed = true;
            pool.Free(offset, capacity, lastUseSubmission);
        }
    }
}

/// <summary>
/// Bumped whenever any mesh's pool range, contents or submesh table changes: the GPU-driven draw
/// table (which bakes each draw group's firstIndex/vertexOffset/indexCount) is rebuilt only then.
/// </summary>
internal static class MeshGeometry
{
    internal static int Version;
}
