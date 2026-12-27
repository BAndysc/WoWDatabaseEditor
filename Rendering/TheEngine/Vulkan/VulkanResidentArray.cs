using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using TheEngine.Resources;
using VMASharp;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace TheEngine.Vulkan;

/// <summary>
/// A device-local std430 array that stays on the GPU across frames and is updated in place, a few
/// elements at a time (e.g. per-instance data: only the instances whose data changed are written).
/// Writes are recorded into the upload command buffer that runs before the frame, after a barrier
/// that waits for the previous frames' reads (see VulkanRenderBackend.RecordPendingBufferUploads), so
/// an in-place update never races a frame still drawing with the old value. Growing copies the old
/// contents on the GPU (queued after the writes already queued into it) and repoints <see cref="Buffer"/>;
/// grow only before the frame's draws are recorded (descriptor sets are cached per frame by object).
/// Render-thread only.
/// </summary>
internal sealed unsafe class VulkanResidentArray<T> : INativeBuffer<T>, IVulkanBuffer where T : unmanaged
{
    private readonly VulkanRenderBackend backend;
    private readonly VulkanContext ctx;
    private readonly string name;
    private VkBuffer buffer;
    private VmaAllocation memory;
    private int capacity;
    private readonly BufferUsageFlags extraUsage;
    private bool disposed;

    private static readonly int Stride = Unsafe.SizeOf<T>();

    public VulkanResidentArray(VulkanRenderBackend backend, int initialCapacity, string name, BufferUsageFlags extraUsage = 0)
    {
        this.extraUsage = extraUsage;
        this.backend = backend;
        ctx = backend.Context;
        this.name = name;
        capacity = Math.Max(1, initialCapacity);
        (buffer, memory) = Create(capacity);
        backend.EnqueueBufferFill(buffer);
    }

    public BufferTypeEnum BufferType => BufferTypeEnum.StructuredBuffer;
    public int Length => capacity;
    public int Capacity => capacity;
    public VkBuffer Buffer => buffer;
    public long SizeInBytes => (long)capacity * Stride;
    public long Offset => 0;

    // lifetime is not tied to frames: a grow or Dispose releases the old buffer via DestroyLater
    public void MarkUsed() { }

    public void EnsureCapacity(int elements)
    {
        // (apart: what the lambda of a grow captures would be allocated here every time)
        if (elements > capacity)
            Grow(elements);
    }

    private void Grow(int elements)
    {
        int newCapacity = Math.Max(elements, capacity * 2);
        var (newBuffer, newMemory) = Create(newCapacity);
        // the tail past the old contents must not be garbage (unwritten slots may still be indexed)
        backend.EnqueueBufferFill(newBuffer);
        var oldBuffer = buffer;
        var oldMemory = memory;
        var allocator = ctx.Allocator;
        long oldBytes = (long)capacity * Stride;
        var tracker = backend;
        backend.EnqueueBufferCopy(oldBuffer, 0, newBuffer, 0, (ulong)oldBytes, () =>
        {
            Vma.DestroyBuffer(allocator, oldBuffer, oldMemory);
            Interlocked.Add(ref tracker.TotalBufferBytesTracker, -oldBytes);
        });
        buffer = newBuffer;
        memory = newMemory;
        capacity = newCapacity;
        backend.ResidentBufferEpoch++;
    }

    /// <summary>Writes <paramref name="values"/>[i] to element <paramref name="indices"/>[i] for every i,
    /// in one staging buffer and one copy (consecutive indices are merged into one region).</summary>
    public void WriteScattered(ReadOnlySpan<int> indices, ReadOnlySpan<T> values)
    {
        if (indices.Length == 0)
            return;
        int regionCount = 1;
        for (int i = 1; i < indices.Length; ++i)
            if (indices[i] != indices[i - 1] + 1)
                regionCount++;
        if (regionsScratch.Length < regionCount)
            regionsScratch = new BufferCopy[Math.Max(regionCount, regionsScratch.Length * 2)];
        var regions = regionsScratch;
        int r = 0;
        int runStart = 0;
        for (int i = 1; i <= indices.Length; ++i)
        {
            if (i < indices.Length && indices[i] == indices[i - 1] + 1)
                continue;
            regions[r++] = new BufferCopy((ulong)runStart * (ulong)Stride, (ulong)indices[runStart] * (ulong)Stride, (ulong)(i - runStart) * (ulong)Stride);
            runStart = i;
        }
        backend.UploadRegionsToDeviceLocal(buffer, MemoryMarshal.AsBytes(values), regions.AsSpan(0, regionCount));
    }

    // the regions of a write, until they are handed over: made once and used in every frame
    private BufferCopy[] regionsScratch = new BufferCopy[16];

    /// <summary>Writes <paramref name="values"/> to elements [start, start + values.Length), in place, ordered after the
    /// previous frames' reads (unlike <see cref="UpdateBuffer(ReadOnlySpan{T})"/>, meant for one-time initialization).</summary>
    public void WriteRange(int start, ReadOnlySpan<T> values)
    {
        if (values.Length == 0)
            return;
        EnsureCapacity(start + values.Length);
        var region = new BufferCopy(0, (ulong)start * (ulong)Stride, (ulong)values.Length * (ulong)Stride);
        backend.UploadRegionsToDeviceLocal(buffer, MemoryMarshal.AsBytes(values), new ReadOnlySpan<BufferCopy>(in region));
    }

    public void UpdateBuffer(ReadOnlySpan<T> newData)
    {
        EnsureCapacity(newData.Length);
        backend.UploadToDeviceLocal(buffer, 0, MemoryMarshal.AsBytes(newData));
    }

    public void UpdateBuffer(ref T newData)
        => UpdateBuffer(MemoryMarshal.CreateReadOnlySpan(ref newData, 1));

    public void Activate(int slot)
    {
    }

    private (VkBuffer, VmaAllocation) Create(int elements)
    {
        var info = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = (ulong)elements * (ulong)Stride,
            Usage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.TransferSrcBit | extraUsage,
            SharingMode = SharingMode.Exclusive,
        };
        var allocInfo = new VmaAllocationCreateInfo
        {
            usage = VmaMemoryUsage.GpuOnly,
            requiredFlags = MemoryPropertyFlags.DeviceLocalBit,
        };
        VkBuffer created;
        VmaAllocation allocation;
        VmaAllocationInfo allocationInfo;
        VulkanContext.Check(Vma.CreateBuffer(ctx.Allocator, &info, &allocInfo, &created, &allocation, &allocationInfo), "vmaCreateBuffer (" + name + ")");
        Interlocked.Add(ref backend.TotalBufferBytesTracker, (long)elements * Stride);
        return (created, allocation);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        var allocator = ctx.Allocator;
        var b = buffer;
        var m = memory;
        ctx.DestroyLater(() => Vma.DestroyBuffer(allocator, b, m));
    }
}
