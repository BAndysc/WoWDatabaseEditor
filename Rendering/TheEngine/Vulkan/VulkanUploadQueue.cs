using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using System.Threading.Tasks.Sources;
using Silk.NET.Vulkan;
using SixLabors.ImageSharp.PixelFormats;
using TheEngine.Resources;
using VMASharp;
using VkBuffer = Silk.NET.Vulkan.Buffer;
using VkSemaphore = Silk.NET.Vulkan.Semaphore;
using VkFormat = Silk.NET.Vulkan.Format;

namespace TheEngine.Vulkan;

/// <summary>
/// Async GPU upload service: a dedicated thread stages texture data and copies it on the transfer
/// queue, parallel to rendering and without the per-texture <c>vkQueueWaitIdle</c> stall of the old
/// <see cref="VulkanContext.OneShot"/> path.
///
/// Each copy signals an increasing value on one timeline semaphore. A texture is only handed back to
/// the game (<see cref="ProcessCompletions"/>) once its value completed, and the graphics submit waits
/// on the timeline (<see cref="CompletedValue"/>) so the cross-queue write is visible before first use.
/// </summary>
internal sealed unsafe class VulkanUploadQueue : IDisposable
{
    private sealed class Request
    {
        public int Width;
        public int Height;
        public Rgba32[][] Mips = null!; // provided level(s); Mips[0] is the base. GenerateMips blit-fills the rest.
        public bool GenerateMips;
        public byte[]? CompressedData; // instead of Mips: the levels one after another
        public int CompressedLevels;
        public VkFormat Format;
        public FilteringMode Filtering;
        public WrapMode Wrapping;
        public UploadCompletionSource Source = null!;
    }

    private sealed class InFlight
    {
        public ulong Value;
        public CommandBuffer Cmd;
        public VkBuffer Staging;
        public VmaAllocation StagingMemory;
        public VulkanTexture Texture = null!;
        public UploadCompletionSource Source = null!;
    }

    // Pooled IValueTaskSource: makes an upload awaitable with no per-texture TaskCompletionSource/closure
    // allocation. Completed on the render thread in ProcessCompletions; RunContinuationsAsynchronously is
    // left false so the awaiter resumes inline on the completer (the render thread, where AddTexture runs).
    private sealed class UploadCompletionSource : IValueTaskSource<INativeTexture>
    {
        private ManualResetValueTaskSourceCore<INativeTexture> core;
        private VulkanUploadQueue owner = null!;

        public void Init(VulkanUploadQueue o) { owner = o; core.Reset(); }
        public ValueTask<INativeTexture> Task => new(this, core.Version);
        public void Complete(INativeTexture? tex) => core.SetResult(tex!);

        public INativeTexture GetResult(short token)
        {
            try { return core.GetResult(token); }
            finally { owner.ReturnSource(this); }
        }
        public ValueTaskSourceStatus GetStatus(short token) => core.GetStatus(token);
        public void OnCompleted(Action<object?> continuation, object? state, short token, ValueTaskSourceOnCompletedFlags flags)
            => core.OnCompleted(continuation, state, token, flags);
    }

    private readonly VulkanContext ctx;
    private readonly CommandPool pool;
    private readonly VkSemaphore timeline;
    private readonly Thread thread;
    private readonly BlockingCollection<Request> requests = new(new ConcurrentQueue<Request>());
    private readonly List<InFlight> inFlight = new();
    private readonly ConcurrentQueue<InFlight> ready = new();
    private readonly ConcurrentStack<UploadCompletionSource> sourcePool = new();
    private readonly ConcurrentStack<Request> requestPool = new();
    private readonly ConcurrentStack<InFlight> inFlightPool = new();
    private ulong nextValue;
    private volatile bool disposed;

    private UploadCompletionSource RentSource()
    {
        if (!sourcePool.TryPop(out var s)) s = new UploadCompletionSource();
        s.Init(this);
        return s;
    }
    private void ReturnSource(UploadCompletionSource s) => sourcePool.Push(s);
    private Request RentRequest() => requestPool.TryPop(out var r) ? r : new Request();
    private void ReturnRequest(Request r) { r.Mips = null!; r.CompressedData = null; r.Source = null!; requestPool.Push(r); }
    private InFlight RentInFlight() => inFlightPool.TryPop(out var f) ? f : new InFlight();
    private void ReturnInFlight(InFlight f) { f.Texture = null!; f.Source = null!; inFlightPool.Push(f); }

    public VulkanUploadQueue(VulkanContext ctx)
    {
        this.ctx = ctx;

        // command buffers submitted to TransferQueue must come from a pool of that queue's family
        var poolInfo = new CommandPoolCreateInfo
        {
            SType = StructureType.CommandPoolCreateInfo,
            QueueFamilyIndex = ctx.TransferQueueFamily,
            Flags = CommandPoolCreateFlags.TransientBit | CommandPoolCreateFlags.ResetCommandBufferBit,
        };
        VulkanContext.Check(ctx.vk.CreateCommandPool(ctx.Device, in poolInfo, null, out pool), "upload pool");

        var typeInfo = new SemaphoreTypeCreateInfo
        {
            SType = StructureType.SemaphoreTypeCreateInfo,
            SemaphoreType = SemaphoreType.Timeline,
            InitialValue = 0,
        };
        var semInfo = new SemaphoreCreateInfo { SType = StructureType.SemaphoreCreateInfo, PNext = &typeInfo };
        VulkanContext.Check(ctx.vk.CreateSemaphore(ctx.Device, in semInfo, null, out timeline), "upload timeline");

        thread = new Thread(Run) { Name = "VulkanUploadQueue", IsBackground = true };
        thread.Start();
    }

    /// <summary>The timeline semaphore and the value the render thread's graphics submit should wait
    /// on so every completed upload's write is visible before the queue samples it. Safe to call from
    /// the render thread; <c>vkGetSemaphoreCounterValue</c> needs no external synchronization.</summary>
    public VkSemaphore TimelineSemaphore => timeline;

    public ulong CompletedValue
    {
        get
        {
            ulong v = 0;
            ctx.vk.GetSemaphoreCounterValue(ctx.Device, timeline, &v);
            return v;
        }
    }

    /// <summary>Queues a texture upload and returns a ValueTask that completes (on the render thread, via
    /// <see cref="ProcessCompletions"/>) once the GPU copy is done. Callable from any thread.</summary>
    public ValueTask<INativeTexture> UploadTexture(int width, int height, Rgba32[][] mips, bool generateMips, FilteringMode filtering, WrapMode wrapping)
    {
        var src = RentSource();
        if (disposed)
        {
            src.Complete(null);
            return src.Task;
        }
        var req = RentRequest();
        req.Width = width;
        req.Height = height;
        req.Mips = mips;
        req.Format = VkFormat.R8G8B8A8Unorm;
        req.GenerateMips = generateMips;
        req.Filtering = filtering;
        req.Wrapping = wrapping;
        req.Source = src;
        requests.Add(req);
        return src.Task;
    }

    public ValueTask<INativeTexture> UploadCompressedTexture(int width, int height, byte[] data, int levels, VkFormat format, FilteringMode filtering, WrapMode wrapping)
    {
        var src = RentSource();
        if (disposed)
        {
            src.Complete(null);
            return src.Task;
        }
        var req = RentRequest();
        req.Width = width;
        req.Height = height;
        req.CompressedData = data;
        req.CompressedLevels = levels;
        req.Format = format;
        req.GenerateMips = false;
        req.Filtering = filtering;
        req.Wrapping = wrapping;
        req.Source = src;
        requests.Add(req);
        return src.Task;
    }

    /// <summary>Render-thread pump: completes the awaiters of uploads finished on the GPU. Call once per
    /// frame (e.g. from BeginFrame), outside a rendering pass. What waited for a texture goes on in here (it can be a
    /// whole model), so it has a part of the frame only: the rest is for the next one.</summary>
    public void ProcessCompletions()
    {
        long start = System.Diagnostics.Stopwatch.GetTimestamp();
        while (System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalMilliseconds < Utils.TheEngineSynchronizationContext.FrameBudgetMs &&
               ready.TryDequeue(out var f))
        {
            var src = f.Source;
            var tex = f.Texture;
            ReturnInFlight(f);
            src.Complete(tex); // resumes the awaiter inline on this (render) thread
        }
    }

    private void Run()
    {
        while (!disposed)
        {
            Reclaim();
            // While uploads are in flight, poll often to reclaim staging promptly; when fully idle
            // block until the next request arrives.
            int timeoutMs = inFlight.Count > 0 ? 1 : -1;
            if (!requests.TryTake(out var req, timeoutMs))
                continue;
            var src = req.Source;
            try
            {
                Submit(req);
            }
            catch (Exception e)
            {
                Console.WriteLine($"[VulkanUploadQueue] upload failed: {e}");
                src.Complete(null); // unblock the awaiter; caller falls back to EmptyTexture
            }
            ReturnRequest(req);
        }
    }

    private void Submit(Request req)
    {
        int width = req.Width, height = req.Height;
        var mips = req.Mips;
        var compressed = req.CompressedData;
        uint mipLevels = compressed != null ? (uint)req.CompressedLevels : req.GenerateMips ? MipCount(width, height) : (uint)mips.Length;
        // vkCmdBlitImage needs a graphics-capable queue, which the transfer queue usually is not
        // (a blit there loses the device on NVIDIA): the missing levels are built on the CPU instead.
        if (compressed == null && mipLevels > mips.Length)
            mips = GenerateMipsOnCpu(mips, width, height, (int)mipLevels);
        int provided = compressed != null ? req.CompressedLevels : mips.Length;
        var usage = ImageUsageFlags.SampledBit | ImageUsageFlags.TransferSrcBit | ImageUsageFlags.TransferDstBit;
        // A separate transfer family writes the image and the graphics family samples it: concurrent
        // sharing avoids queue-family ownership transfers (same-family fallback needs none).
        VulkanTexture texture;
        if (ctx.TransferQueueFamily != ctx.QueueFamily)
        {
            uint* fams = stackalloc uint[2] { ctx.QueueFamily, ctx.TransferQueueFamily };
            texture = new VulkanTexture(ctx, width, height, req.Format, mipLevels, usage,
                ImageAspectFlags.ColorBit, 1, new ReadOnlySpan<uint>(fams, 2));
        }
        else
            texture = new VulkanTexture(ctx, width, height, req.Format, mipLevels, usage,
                ImageAspectFlags.ColorBit);
        texture.SetFiltering(req.Filtering);
        texture.SetWrapping(req.Wrapping);

        // One staging buffer holds the provided level(s); one copy command moves them.
        long total = 0;
        for (int m = 0; m < provided; m++)
            total += VulkanTexture.LevelSize(req.Format, Math.Max(1, width >> m), Math.Max(1, height >> m));
        var (staging, stagingMemory, mapped) = CreateStaging(total);
        if (compressed != null)
            compressed.AsSpan(0, (int)total).CopyTo(new Span<byte>((void*)mapped, (int)total));

        BufferImageCopy* regions = stackalloc BufferImageCopy[provided];
        long offset = 0;
        for (int m = 0; m < provided; m++)
        {
            int w = Math.Max(1, width >> m);
            int h = Math.Max(1, height >> m);
            int bytes = (int)VulkanTexture.LevelSize(req.Format, w, h);
            if (compressed == null)
            {
                fixed (Rgba32* srcPix = mips[m])
                    Unsafe.CopyBlockUnaligned((byte*)mapped + offset, srcPix, (uint)bytes);
            }
            regions[m] = new BufferImageCopy
            {
                BufferOffset = (ulong)offset,
                ImageSubresource = new ImageSubresourceLayers(ImageAspectFlags.ColorBit, (uint)m, 0, 1),
                ImageExtent = new Extent3D((uint)w, (uint)h, 1),
            };
            offset += bytes;
        }

        var cmd = AllocCmd();
        var begin = new CommandBufferBeginInfo
        {
            SType = StructureType.CommandBufferBeginInfo,
            Flags = CommandBufferUsageFlags.OneTimeSubmitBit,
        };
        ctx.vk.BeginCommandBuffer(cmd, in begin);
        texture.TransitionTo(cmd, ImageLayout.TransferDstOptimal);
        ctx.vk.CmdCopyBufferToImage(cmd, staging, texture.Image, ImageLayout.TransferDstOptimal, (uint)provided, regions);
        // Leave the image ready to sample; same queue family ⇒ no ownership transfer, and the graphics
        // queue waits on the timeline (CompletedValue) so this layout/write is visible before use.
        texture.TransitionTo(cmd, ImageLayout.ShaderReadOnlyOptimal);
        ctx.vk.EndCommandBuffer(cmd);

        ulong value = ++nextValue;
        var cmdInfo = new CommandBufferSubmitInfo { SType = StructureType.CommandBufferSubmitInfo, CommandBuffer = cmd };
        var signal = new SemaphoreSubmitInfo
        {
            SType = StructureType.SemaphoreSubmitInfo,
            Semaphore = timeline,
            Value = value,
            StageMask = PipelineStageFlags2.AllCommandsBit,
        };
        var submit = new SubmitInfo2
        {
            SType = StructureType.SubmitInfo2,
            CommandBufferInfoCount = 1,
            PCommandBufferInfos = &cmdInfo,
            SignalSemaphoreInfoCount = 1,
            PSignalSemaphoreInfos = &signal,
        };
        // Dedicated transfer queue ⇒ this thread is its only user (no lock). Shared-queue fallback ⇒
        // serialize against the render thread's submits.
        if (ctx.HasDedicatedTransferQueue)
            VulkanContext.Check(ctx.vk.QueueSubmit2(ctx.TransferQueue, 1, in submit, default), "upload submit");
        else
            lock (ctx.QueueSubmitLock)
                VulkanContext.Check(ctx.vk.QueueSubmit2(ctx.TransferQueue, 1, in submit, default), "upload submit");

        var f = RentInFlight();
        f.Value = value;
        f.Cmd = cmd;
        f.Staging = staging;
        f.StagingMemory = stagingMemory;
        f.Texture = texture;
        f.Source = req.Source;
        inFlight.Add(f);
    }

    /// <summary>Frees staging buffers / command buffers of completed uploads and hands the finished
    /// textures to the render thread. Runs on the upload thread (sole owner of the command pool).</summary>
    private void Reclaim()
    {
        if (inFlight.Count == 0)
            return;
        ulong completed = CompletedValue;
        for (int i = inFlight.Count - 1; i >= 0; i--)
        {
            var f = inFlight[i];
            if (f.Value > completed)
                continue;
            ctx.vk.FreeCommandBuffers(ctx.Device, pool, 1, in f.Cmd);
            Vma.DestroyBuffer(ctx.Allocator, f.Staging, f.StagingMemory);
            ready.Enqueue(f); // ProcessCompletions completes the awaiter and recycles f
            inFlight.RemoveAt(i);
        }
    }

    private static uint MipCount(int width, int height)
        => 1 + (uint)Math.Floor(Math.Log2(Math.Max(width, height)));

    /// <summary>Returns the provided levels followed by 2x2 box-filtered levels down to
    /// <paramref name="mipLevels"/> (odd edges clamp to the last row/column).</summary>
    private static Rgba32[][] GenerateMipsOnCpu(Rgba32[][] provided, int width, int height, int mipLevels)
    {
        var result = new Rgba32[mipLevels][];
        Array.Copy(provided, result, provided.Length);
        for (int level = provided.Length; level < mipLevels; level++)
        {
            var src = result[level - 1];
            int srcW = Math.Max(1, width >> (level - 1));
            int srcH = Math.Max(1, height >> (level - 1));
            int dstW = Math.Max(1, width >> level);
            int dstH = Math.Max(1, height >> level);
            var dst = new Rgba32[dstW * dstH];
            for (int y = 0; y < dstH; y++)
            {
                int y0 = Math.Min(y * 2, srcH - 1) * srcW;
                int y1 = Math.Min(y * 2 + 1, srcH - 1) * srcW;
                for (int x = 0; x < dstW; x++)
                {
                    int x0 = Math.Min(x * 2, srcW - 1);
                    int x1 = Math.Min(x * 2 + 1, srcW - 1);
                    Rgba32 a = src[y0 + x0], b = src[y0 + x1], c = src[y1 + x0], d = src[y1 + x1];
                    dst[y * dstW + x] = new Rgba32(
                        (byte)((a.R + b.R + c.R + d.R + 2) >> 2),
                        (byte)((a.G + b.G + c.G + d.G + 2) >> 2),
                        (byte)((a.B + b.B + c.B + d.B + 2) >> 2),
                        (byte)((a.A + b.A + c.A + d.A + 2) >> 2));
                }
            }
            result[level] = dst;
        }
        return result;
    }

    private CommandBuffer AllocCmd()
    {
        var alloc = new CommandBufferAllocateInfo
        {
            SType = StructureType.CommandBufferAllocateInfo,
            CommandPool = pool,
            Level = CommandBufferLevel.Primary,
            CommandBufferCount = 1,
        };
        VulkanContext.Check(ctx.vk.AllocateCommandBuffers(ctx.Device, in alloc, out var cmd), "upload cmd alloc");
        return cmd;
    }

    private (VkBuffer buffer, VmaAllocation memory, IntPtr mapped) CreateStaging(long bytes)
    {
        var info = new BufferCreateInfo
        {
            SType = StructureType.BufferCreateInfo,
            Size = (ulong)bytes,
            Usage = BufferUsageFlags.TransferSrcBit,
            SharingMode = SharingMode.Exclusive,
        };
        var allocInfo = new VmaAllocationCreateInfo
        {
            flags = VmaAllocationCreateFlagBits.VmaAllocationCreateMappedBit,
            usage = VmaMemoryUsage.CpuToGpu,
            requiredFlags = MemoryPropertyFlags.HostVisibleBit | MemoryPropertyFlags.HostCoherentBit,
        };
        VkBuffer buffer;
        VmaAllocation memory;
        VmaAllocationInfo allocationInfo;
        VulkanContext.Check(Vma.CreateBuffer(ctx.Allocator, &info, &allocInfo, &buffer, &memory, &allocationInfo), "upload staging");
        return (buffer, memory, (IntPtr)allocationInfo.pMappedData);
    }

    public void Dispose()
    {
        if (disposed)
            return;
        disposed = true;
        requests.CompleteAdding();
        thread.Join();
        // Drain anything still in flight (GPU is idle by shutdown time).
        ctx.vk.DeviceWaitIdle(ctx.Device);
        foreach (var f in inFlight)
        {
            ctx.vk.FreeCommandBuffers(ctx.Device, pool, 1, in f.Cmd);
            Vma.DestroyBuffer(ctx.Allocator, f.Staging, f.StagingMemory);
            f.Texture.Dispose();
        }
        inFlight.Clear();
        // done, but no frame came any more to hand them over: nobody else knows them
        while (ready.TryDequeue(out var f))
            f.Texture.Dispose();
        ctx.vk.DestroySemaphore(ctx.Device, timeline, null);
        ctx.vk.DestroyCommandPool(ctx.Device, pool, null);
    }
}
