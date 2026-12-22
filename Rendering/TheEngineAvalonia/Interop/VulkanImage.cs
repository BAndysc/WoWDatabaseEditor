using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Platform;
using Avalonia.Vulkan;
using Silk.NET.Core.Native;
using Silk.NET.Direct3D11;
using Silk.NET.DXGI;
using Silk.NET.Vulkan;
using Silk.NET.Vulkan.Extensions.EXT;
using Silk.NET.Vulkan.Extensions.KHR;
using SilkNetDemo;
using static Silk.NET.Core.Native.SilkMarshal;
using Device = Silk.NET.Vulkan.Device;
using Format = Silk.NET.Vulkan.Format;

namespace GpuInterop.VulkanDemo;

public unsafe class VulkanImage : IDisposable
    {
        private readonly VulkanContext _vk;
        private readonly Instance _instance;
        private readonly Device _device;
        private readonly PhysicalDevice _physicalDevice;
        private readonly VulkanCommandBufferPool _commandBufferPool;
        private ImageLayout _currentLayout;
        private AccessFlags _currentAccessFlags;
        private ImageUsageFlags _imageUsageFlags { get; }
        private ImageView _imageView { get; set; }
        private DeviceMemory _imageMemory { get; set; }
        private ComPtr<ID3D11Texture2D> _d3dTexture2D;
        
        internal Image InternalHandle { get; private set; }
        internal Format Format { get; }
        internal ImageAspectFlags AspectFlags { get; }
        
        public ulong Handle => InternalHandle.Handle;
        public ulong ViewHandle => _imageView.Handle;
        public uint UsageFlags => (uint) _imageUsageFlags;
        public ulong MemoryHandle => _imageMemory.Handle;
        public DeviceMemory DeviceMemory => _imageMemory;
        public uint MipLevels { get; }
        public Vk Api { get; }
        public PixelSize Size { get; }
        public ulong MemorySize { get; }
        public uint CurrentLayout => (uint) _currentLayout;

        private bool _hasIOSurface;
        private readonly bool _isDmaBuf;
        private readonly ulong _dmaBufOffset, _dmaBufStride;
        private const ulong DrmFormatModLinear = 0;
        // DRM_FORMAT_ABGR8888, the DRM name of R8G8B8A8Unorm
        private const uint DrmFormatAbgr8888 = 'A' | ('B' << 8) | ('2' << 16) | ('4' << 24);

        public VulkanImage(VulkanContext vk, uint format, PixelSize size,
            bool exportable, IReadOnlyList<string> supportedHandleTypes)
        {
            _vk = vk;
            _instance = vk.Instance;
            _device = vk.Device;
            _physicalDevice = vk.PhysicalDevice;
            _commandBufferPool = vk.Pool;
            Format = (Format)format;
            Api = vk.Api;
            Size = size;
            MipLevels = 1;//mipLevels;
            _isDmaBuf = exportable && vk.UseDmaBuf;
            // linear dma-buf images may support rendering but not transfers (e.g. Mesa Venus)
            _imageUsageFlags = _isDmaBuf
                ? ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.SampledBit
                : ImageUsageFlags.ColorAttachmentBit | ImageUsageFlags.TransferDstBit |
                  ImageUsageFlags.TransferSrcBit | ImageUsageFlags.SampledBit;
            
            //MipLevels = MipLevels != 0 ? MipLevels : (uint)Math.Floor(Math.Log(Math.Max(Size.Width, Size.Height), 2));

            var handleType = RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ?
                (supportedHandleTypes.Contains(KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureNtHandle)
                 && !supportedHandleTypes.Contains(KnownPlatformGraphicsExternalImageHandleTypes.VulkanOpaqueNtHandle) ?
                    ExternalMemoryHandleTypeFlags.D3D11TextureBit :
                    ExternalMemoryHandleTypeFlags.OpaqueWin32Bit) :
                _isDmaBuf ? ExternalMemoryHandleTypeFlags.DmaBufBitExt :
                ExternalMemoryHandleTypeFlags.OpaqueFDBit;

            // the linear layout is the one every importer understands
            var linearModifier = DrmFormatModLinear;
            var modifierListCreateInfo = new ImageDrmFormatModifierListCreateInfoEXT
            {
                SType = StructureType.ImageDrmFormatModifierListCreateInfoExt,
                DrmFormatModifierCount = 1,
                PDrmFormatModifiers = &linearModifier
            };

            var externalMemoryCreateInfo = new ExternalMemoryImageCreateInfo
            {
                SType = StructureType.ExternalMemoryImageCreateInfo,
                PNext = _isDmaBuf ? &modifierListCreateInfo : null,
                HandleTypes = handleType
            };

            
            var ioSurfaceCreateInfo = new ExportMetalObjectCreateInfoEXT
            {
                SType = StructureType.ExportMetalObjectCreateInfoExt,
                ExportObjectType = ExportMetalObjectTypeFlagsEXT.IosurfaceBitExt
            };

            _hasIOSurface = exportable && RuntimeInformation.IsOSPlatform(OSPlatform.OSX);
            
            var imageCreateInfo = new ImageCreateInfo
            {
                PNext = exportable ?
                    RuntimeInformation.IsOSPlatform(OSPlatform.OSX) ?
                        &ioSurfaceCreateInfo : 
                        &externalMemoryCreateInfo : null,
                SType = StructureType.ImageCreateInfo,
                ImageType = ImageType.Type2D,
                Format = Format,
                Extent =
                    new Extent3D((uint?)Size.Width,
                        (uint?)Size.Height, 1),
                MipLevels = MipLevels,
                ArrayLayers = 1,
                Samples = SampleCountFlags.Count1Bit,
                Tiling = Tiling,
                Usage = _imageUsageFlags,
                SharingMode = SharingMode.Exclusive,
                InitialLayout = ImageLayout.Undefined,
                Flags = _isDmaBuf ? ImageCreateFlags.None : ImageCreateFlags.CreateMutableFormatBit
            };

            Api
                .CreateImage(_device, in imageCreateInfo, null, out var image).ThrowOnError();
            InternalHandle = image;

            if (!exportable || !RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
            {

                Api.GetImageMemoryRequirements(_device, InternalHandle,
                    out var memoryRequirements);

                var dedicatedAllocation = new MemoryDedicatedAllocateInfoKHR
                {
                    SType = StructureType.MemoryDedicatedAllocateInfoKhr, Image = image
                };

                var fdExport = new ExportMemoryAllocateInfo
                {
                    HandleTypes = handleType,
                    SType = StructureType.ExportMemoryAllocateInfo,
                    PNext = &dedicatedAllocation
                };

                ImportMemoryWin32HandleInfoKHR handleImport = default;
                if (handleType == ExternalMemoryHandleTypeFlags.D3D11TextureBit && exportable)
                {
                    if (vk.D3DDevice.Handle == null)
                        throw new NotSupportedException("Vulkan D3DDevice wasn't created");
                    _d3dTexture2D = D3DMemoryHelper.CreateMemoryHandle(vk.D3DDevice, size, Format);

                    handleImport = new ImportMemoryWin32HandleInfoKHR
                    {
                        PNext = &dedicatedAllocation,
                        SType = StructureType.ImportMemoryWin32HandleInfoKhr,
                        HandleType = ExternalMemoryHandleTypeFlags.D3D11TextureBit,
                        Handle = CreateDxgiSharedHandle()
                    };
                }

                var memoryAllocateInfo = new MemoryAllocateInfo
                {
                    PNext =
                        exportable ? handleImport.Handle != IntPtr.Zero ? &handleImport : &fdExport : null,
                    SType = StructureType.MemoryAllocateInfo,
                    AllocationSize = memoryRequirements.Size,
                    MemoryTypeIndex = (uint)VulkanMemoryHelper.FindSuitableMemoryTypeIndex(
                        Api,
                        _physicalDevice,
                        memoryRequirements.MemoryTypeBits, MemoryPropertyFlags.DeviceLocalBit)
                };

                Api.AllocateMemory(_device, in memoryAllocateInfo, null,
                    out var imageMemory).ThrowOnError();

                _imageMemory = imageMemory;


                MemorySize = memoryRequirements.Size;

                Api.BindImageMemory(_device, InternalHandle, _imageMemory, 0).ThrowOnError();
            }

            if (_isDmaBuf)
            {
                var plane = new ImageSubresource { AspectMask = ImageAspectFlags.MemoryPlane0BitExt };
                Api.GetImageSubresourceLayout(_device, InternalHandle, in plane, out var layout);
                _dmaBufOffset = layout.Offset;
                _dmaBufStride = layout.RowPitch;
            }

            var componentMapping = new ComponentMapping(
                ComponentSwizzle.Identity,
                ComponentSwizzle.Identity,
                ComponentSwizzle.Identity,
                ComponentSwizzle.Identity);

            AspectFlags = ImageAspectFlags.ColorBit;

            var subresourceRange = new ImageSubresourceRange(AspectFlags, 0, MipLevels, 0, 1);

            var imageViewCreateInfo = new ImageViewCreateInfo
            {
                SType = StructureType.ImageViewCreateInfo,
                Image = InternalHandle,
                ViewType = ImageViewType.Type2D,
                Format = Format,
                Components = componentMapping,
                SubresourceRange = subresourceRange
            };

            Api
                .CreateImageView(_device, in imageViewCreateInfo, null, out var imageView)
                .ThrowOnError();

            _imageView = imageView;

            _currentLayout = ImageLayout.Undefined;

            TransitionLayout(ImageLayout.ColorAttachmentOptimal, AccessFlags.NoneKhr);
        }

        private IntPtr CreateDxgiSharedHandle()
        {
            using var dxgiResource = _d3dTexture2D.QueryInterface<IDXGIResource1>();

            void* sharedHandle;
            ThrowHResult(dxgiResource.CreateSharedHandle(
                (SecurityAttributes*) null,
                DXGI.SharedResourceRead | DXGI.SharedResourceWrite,
                (char*)null,
                &sharedHandle));

            return (IntPtr)sharedHandle;
        }

        public int ExportFd()
        {
            if (!Api.TryGetDeviceExtension<KhrExternalMemoryFd>(_instance, _device, out var ext))
                throw new InvalidOperationException();
            var info = new MemoryGetFdInfoKHR
            {
                Memory = _imageMemory,
                SType = StructureType.MemoryGetFDInfoKhr,
                HandleType = _isDmaBuf ? ExternalMemoryHandleTypeFlags.DmaBufBitExt : ExternalMemoryHandleTypeFlags.OpaqueFDBit
            };
            ext.GetMemoryF(_device, in info, out var fd).ThrowOnError();
            return fd;
        }
        
        public IntPtr ExportOpaqueNtHandle()
        {
            if (!Api.TryGetDeviceExtension<KhrExternalMemoryWin32>(_instance, _device, out var ext))
                throw new InvalidOperationException();
            var info = new MemoryGetWin32HandleInfoKHR()
            {
                Memory = _imageMemory,
                SType = StructureType.MemoryGetWin32HandleInfoKhr,
                HandleType = ExternalMemoryHandleTypeFlags.OpaqueWin32Bit
            };
            ext.GetMemoryWin32Handle(_device, in info, out var fd).ThrowOnError();
            return fd;
        }

        public IntPtr ExportIOSurface()
        {
            if (!Api.TryGetDeviceExtension<ExtMetalObjects>(_instance, _device, out var ext))
                throw new InvalidOperationException();
            var surfaceExport = new ExportMetalIOSurfaceInfoEXT
            {
                SType = StructureType.ExportMetalIOSurfaceInfoExt,
                Image = InternalHandle
            };
            var export = new ExportMetalObjectsInfoEXT()
            {
                SType = StructureType.ExportMetalObjectsInfoExt,
                PNext = &surfaceExport
            };
            ext.ExportMetalObjects(_device, ref export);
            if (surfaceExport.IoSurface == IntPtr.Zero)
                throw new Exception("Unable to export IOSurfaceRef");
            return surfaceExport.IoSurface;
        }
        
        /// <summary>The layout the importer needs to read an exported dma-buf; null for other handle types.</summary>
        public PlatformGraphicsExternalImageDmaBufProperties? DmaBufProperties => !_isDmaBuf
            ? null
            : new PlatformGraphicsExternalImageDmaBufProperties
            {
                DrmFormat = DrmFormatAbgr8888,
                DrmModifier = DrmFormatModLinear,
                PlaneCount = 1,
                PlaneOffsets = new[] { (uint)_dmaBufOffset },
                PlaneStrides = new[] { (uint)_dmaBufStride }
            };

        public IPlatformHandle Export()
        {
            if (RuntimeInformation.IsOSPlatform(OSPlatform.Windows))
            {
                if (_d3dTexture2D.Handle != null)
                {
                    return new PlatformHandle(
                        CreateDxgiSharedHandle(),
                        KnownPlatformGraphicsExternalImageHandleTypes.D3D11TextureNtHandle);
                }

                return new PlatformHandle(ExportOpaqueNtHandle(),
                    KnownPlatformGraphicsExternalImageHandleTypes.VulkanOpaqueNtHandle);
            }
            else if (RuntimeInformation.IsOSPlatform(OSPlatform.OSX))
                return new PlatformHandle(ExportIOSurface(),
                    KnownPlatformGraphicsExternalImageHandleTypes.IOSurfaceRef);
            else
                return new PlatformHandle(new IntPtr(ExportFd()), _isDmaBuf
                    ? KnownPlatformGraphicsExternalImageHandleTypes.DmaBufFileDescriptor
                    : KnownPlatformGraphicsExternalImageHandleTypes.VulkanOpaquePosixFileDescriptor);
        }

        public ImageTiling Tiling => _isDmaBuf ? ImageTiling.DrmFormatModifierExt : ImageTiling.Optimal;

        public bool IsDirectXBacked => _d3dTexture2D.Handle != null;
        
        internal void TransitionLayout(CommandBuffer commandBuffer,
            ImageLayout fromLayout, AccessFlags fromAccessFlags,
            ImageLayout destinationLayout, AccessFlags destinationAccessFlags)
        {
            VulkanMemoryHelper.TransitionLayout(Api, commandBuffer, InternalHandle,
                fromLayout,
                fromAccessFlags,
                destinationLayout, destinationAccessFlags,
                MipLevels);
            
            _currentLayout = destinationLayout;
            _currentAccessFlags = destinationAccessFlags;
        }

        internal void TransitionLayout(CommandBuffer commandBuffer,
            ImageLayout destinationLayout, AccessFlags destinationAccessFlags)
            => TransitionLayout(commandBuffer, _currentLayout, _currentAccessFlags, destinationLayout,
                destinationAccessFlags);
        
        
        internal void TransitionLayout(ImageLayout destinationLayout, AccessFlags destinationAccessFlags)
        {
            var commandBuffer = _commandBufferPool.CreateCommandBuffer();
            commandBuffer.BeginRecording();
            TransitionLayout(commandBuffer.InternalHandle, destinationLayout, destinationAccessFlags);
            commandBuffer.EndRecording();
            commandBuffer.Submit();
        }

        public void TransitionLayout(uint destinationLayout, uint destinationAccessFlags)
        {
            TransitionLayout((ImageLayout)destinationLayout, (AccessFlags)destinationAccessFlags);
        }

        public unsafe void Dispose()
        {
            Api.DestroyImageView(_device, _imageView, null);
            Api.DestroyImage(_device, InternalHandle, null);
            Api.FreeMemory(_device, _imageMemory, null);

            _imageView = default;
            InternalHandle = default;
            _imageMemory = default;
        }
    }
