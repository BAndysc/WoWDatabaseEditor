using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Silk.NET.Vulkan;
using TheEngine.Interfaces;
using VMASharp;
using VkBuffer = Silk.NET.Vulkan.Buffer;

namespace TheEngine.Vulkan;

/// <summary>
/// Static set-3 global buffer: a single persistent device-local (VRAM) backing shared by all frame
/// slots, handed out in fixed-size slots via a slab free-list. Written only when its contents change
/// (tile load/unload), through staging copies recorded before the next frame submission, so unlike
/// <see cref="VulkanGlobalBuffer{T}"/> it is not re-uploaded per frame. See
/// <see cref="IStaticGlobalBuffer{T}"/> for the safety model.
/// It is read per vertex (terrain heights): in host-visible memory, which past the small BAR window
/// is system RAM on a discrete GPU, every pass fetched every terrain vertex over PCIe.
/// </summary>
internal sealed unsafe class VulkanStaticGlobalBuffer<T> : VulkanGlobalBufferBase, IStaticGlobalBuffer<T>
    where T : unmanaged
{
    private readonly VulkanRenderBackend backend;
    private readonly VulkanContext ctx;
    private readonly int slotElementCount;

    private VkBuffer buffer;
    private VmaAllocation memory;
    private int capacitySlots;

    // slab allocator: nextSlot is the high-water mark of never-yet-allocated slots; freeSlots holds
    // returned slots (pushed only after DestroyLater confirms no in-flight frame still reads them).
    private int nextSlot;
    private readonly Stack<int> freeSlots = new();

    public int SlotElementCount => slotElementCount;

    private long SlotBytes => (long)slotElementCount * Unsafe.SizeOf<T>();

    internal VulkanStaticGlobalBuffer(VulkanRenderBackend backend, VulkanContext ctx, uint binding,
        int slotElementCount, int initialSlots)
        : base(binding)
    {
        this.backend = backend;
        this.ctx = ctx;
        this.slotElementCount = slotElementCount;
        Alloc(Math.Max(1, initialSlots));
    }

    // single backing, identical for every frame slot
    internal override void NotifyFrameSlot(int frameSlot) { }

    internal override void FillDescriptor(int frameSlot, out DescriptorBufferInfo info)
        => info = new DescriptorBufferInfo(buffer, 0, (ulong)(capacitySlots * SlotBytes));

    public int Allocate()
    {
        int slot;
        if (freeSlots.Count > 0)
            slot = freeSlots.Pop();
        else
        {
            if (nextSlot >= capacitySlots)
                Grow(nextSlot + 1);
            slot = nextSlot++;
        }
        return slot * slotElementCount;
    }

    public void Write(int elementOffset, ReadOnlySpan<T> data)
    {
        if (elementOffset % slotElementCount != 0 || data.Length > slotElementCount)
            throw new ArgumentOutOfRangeException(nameof(data), $"Write must target one slot ({slotElementCount} elements) at a slot start");
        // the slot is not referenced by any draw before the caller publishes its offset, and the copy
        // is recorded before the next submission, i.e. before any draw that can see the offset
        backend.UploadToDeviceLocal(buffer, (ulong)((long)elementOffset * Unsafe.SizeOf<T>()), MemoryMarshal.AsBytes(data));
    }

    public void Free(int elementOffset)
    {
        int slot = elementOffset / slotElementCount;
        // a draw recorded this frame (or in a still-pending frame) may reference this slot; don't
        // hand it to a new tenant until those submissions retire, or the new write corrupts an
        // in-flight read (same deferral the engine uses for buffers/textures/bindless slots).
        ctx.DestroyLater(() => freeSlots.Push(slot));
    }

    private void Grow(int neededSlots)
    {
        int newCap = Math.Max(neededSlots, capacitySlots * 2);
        var oldBuffer = buffer;
        var oldMemory = memory;
        long oldBytes = capacitySlots * SlotBytes;

        Alloc(newCap);

        // static contents must survive a grow (the dynamic buffer rewrites every frame; this one does
        // not). The GPU copy is queued after every write already queued into the old backing, and the
        // old backing is freed once the submission carrying the copy completed (in-flight command
        // buffers may still reference it too).
        var allocator = ctx.Allocator;
        if (oldBytes > 0)
            backend.EnqueueBufferCopy(oldBuffer, 0, buffer, 0, (ulong)oldBytes, () => Vma.DestroyBuffer(allocator, oldBuffer, oldMemory));
        else
            ctx.DestroyLater(() => Vma.DestroyBuffer(allocator, oldBuffer, oldMemory));
        // GameSet3 is update-after-bind, so repointing the descriptor at the new backing mid-frame
        // is safe: draws read it after the upload command buffer (submitted first) copied the data.
        backend.RewriteGlobalBufferDescriptorAllSlots(this);
    }

    private void Alloc(int slots)
    {
        ulong size = (ulong)(slots * SlotBytes);
        var bufferInfo = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = size,
            Usage = BufferUsageFlags.StorageBufferBit | BufferUsageFlags.TransferDstBit | BufferUsageFlags.TransferSrcBit,
            SharingMode = SharingMode.Exclusive,
        };
        var allocInfo = new VmaAllocationCreateInfo
        {
            usage = VmaMemoryUsage.GpuOnly,
            requiredFlags = MemoryPropertyFlags.DeviceLocalBit,
        };
        VkBuffer buf;
        VmaAllocation mem;
        VmaAllocationInfo info;
        VulkanContext.Check(Vma.CreateBuffer(ctx.Allocator, &bufferInfo, &allocInfo, &buf, &mem, &info), "vma static global buffer");
        buffer = buf;
        memory = mem;
        capacitySlots = slots;
    }

    internal override void Dispose()
    {
        if (buffer.Handle != 0)
            Vma.DestroyBuffer(ctx.Allocator, buffer, memory);
    }
}
