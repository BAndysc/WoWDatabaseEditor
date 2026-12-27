#if DEBUG
// #define DEBUG_CREATE_CALLSTACK
#endif

using System;
using System.Collections.Generic;
using SixLabors.ImageSharp;
using SixLabors.ImageSharp.PixelFormats;
using TheEngine.Resources;
using TheEngine.Handles;
using TheEngine.Interfaces;
using TheMaths;

namespace TheEngine.Managers
{
    internal class Texture : ITexture
    {
        private readonly Engine engine;

        public Texture(Engine engine ,TextureHandle handle, INativeTexture nativeTexture)
        {
            this.engine = engine;
            Handle = handle;
            NativeTexture = nativeTexture;
        }

        ~Texture()
        {
            engine.textureManager.AddToDisposeList(this);
        }

        public TextureHandle Handle { get; }
        public int Width => NativeTexture.Width;
        public int Height => NativeTexture.Height;
        internal INativeTexture NativeTexture { get; }
    }

    internal class TextureManager : ITextureManager, IDisposable
    {
        private readonly Engine engine;
        private Dictionary<string, ITexture> texturesByPath;
        #if DEBUG_CREATE_CALLSTACK
        private Dictionary<TextureHandle, System.Diagnostics.StackTrace> createCallStack = new();
        #endif
        
        public ITexture EmptyTexture { get; private set; }
        private INativeTexture emptyTextureImpl { get; set; }
        private int disposeIndex = 0;
        private List<Texture>[] disposeLists = [new(), new()];
        private List<WeakReference<Texture>?> allTextures;

        internal TextureManager(Engine engine)
        {
            texturesByPath = new Dictionary<string, ITexture>();
            allTextures = new();
            this.engine = engine;

            EmptyTexture = CreateTexture(new uint[] { 0xFFFFFFFF }, 1, 1);
            emptyTextureImpl = ((Texture)EmptyTexture).NativeTexture;
        }

        internal ITexture? this[TextureHandle handle]
        {
            get
            {
                return handle.Handle == 0 ? null : allTextures[handle.Handle - 1] != null && allTextures[handle.Handle - 1].TryGetTarget(out var tex) ? tex : null;
            }
        }

        internal IEnumerable<Texture> AllTextures
        {
            get
            {
                foreach (var tex in allTextures)
                {
                    if (tex != null && tex.TryGetTarget(out var target))
                        yield return target;
                }
            }
        }

        /// <summary>Reverse lookup of the file path a texture was loaded from via <see cref="LoadTexture"/>,
        /// for display purposes only (e.g. TexturePickerWindow). Null for procedurally-created textures.</summary>
        internal string? GetPathFor(ITexture texture)
        {
            foreach (var (path, tex) in texturesByPath)
            {
                if (tex == texture)
                    return path;
            }
            return null;
        }

        public void Dispose()
        {
            emptyTextureImpl.Dispose();
            int stillAlive = 0;
            foreach (var tex in allTextures)
            {
                if (tex == null || !tex.TryGetTarget(out var target))
                    continue;
                #if DEBUG_CREATE_CALLSTACK
                Console.WriteLine("Texture not disposed! Created: " + createCallStack[target.Handle].ToString());
                #endif
                stillAlive++;
                target.NativeTexture.Dispose();
            }
            // collected already, and waiting for a next frame which doesn't come
            lock (this)
            {
                foreach (var list in disposeLists)
                {
                    foreach (var texture in list)
                        texture.NativeTexture.Dispose();
                    list.Clear();
                }
            }
            // Usual when a game ends: its textures live as long as what draws with them, and nobody takes a world
            // apart piece by piece before the engine goes. One line, not one for each of them.
            if (stillAlive > 0)
                Console.WriteLine($"{stillAlive} textures were freed with the engine.");
            allTextures.Clear();
            texturesByPath.Clear();
#if DEBUG_CREATE_CALLSTACK
            texturesByPath.Clear();
#endif
        }
        
        private TextureHandle AllocHandle() => new TextureHandle(allTextures.Count + 1);

        private ITexture AddTexture(INativeTexture texture)
        {
            var handle = AllocHandle();
            var tex = new Texture(engine, handle, texture);
            allTextures.Add(new WeakReference<Texture>(tex));
#if DEBUG_CREATE_CALLSTACK
            if (texture != emptyTextureImpl)
                createCallStack[handle] = new System.Diagnostics.StackTrace(2, true);
#endif
            engine.statsManager.TextureBytes += (ulong)texture.SizeInBytes;
            engine.statsManager.Textures++;
            return tex;
        }

        public void DisposeTexture(ITexture? tex)
        {
            if (tex == null)
                return;

            if (tex.Handle.Handle == 0)
                return;

            // already disposed (e.g. by its owner, and now again when it is collected): once is enough, a second
            // time took its size off the statistics again
            if (allTextures[tex.Handle.Handle - 1] == null)
                return;

            var texture = ((Texture)tex);

            if (texture.NativeTexture != emptyTextureImpl)
            {
                texture.NativeTexture.Dispose();
                engine.statsManager.TextureBytes -= (ulong)texture.NativeTexture.SizeInBytes;
                engine.statsManager.Textures--;
            }
#if DEBUG_CREATE_CALLSTACK
            if (tex != null)
               createCallStack.Remove(tex.Handle);
#endif
            allTextures[tex.Handle.Handle - 1] = null;
        }

        public ITexture LoadTexture(string path)
        {
            if (texturesByPath.TryGetValue(path, out var handle))
            {
                return handle;
            }

            using Image<Rgba32> image = Image.Load<Rgba32>(path);
            Rgba32[] array = new Rgba32[image.Width * image.Height];
            image.ProcessPixelRows(x =>
            {
                for (int i = 0; i < x.Height; ++i)
                    x.GetRowSpan(i).CopyTo(array.AsSpan(i * x.Width));
            });

            var texture = CreateTexture(new Rgba32[][]{array}, image.Width, image.Height, true);
            texturesByPath.Add(path, texture);
            return texture;
        }
        
        public ITexture CreateTexture(Vector4[] pixels, int width, int height)
        {
            var texture = engine.Backend.CreateTexture(width, height, pixels);
            return AddTexture(texture);
        }

        public ITexture CreateTexture(float[] pixels, int width, int height)
        {
            var texture = engine.Backend.CreateTexture(width, height, pixels);
            return AddTexture(texture);
        }

        public ITexture CreateTexture(uint[]? pixels, int width, int height, TextureFormat format = TextureFormat.R8G8B8A8)
        {
            var texture = engine.Backend.CreateTexture(width, height, pixels, format);
            return AddTexture(texture);
        }
        
        public ITexture CreateTexture(Rgba32[][] pixels, int width, int height, bool generateMips)
        {
            var texture = engine.Backend.CreateTexture(width, height, pixels, generateMips);
            return AddTexture(texture);
        }

        // Pooled async builder + the backend's pooled IValueTaskSource keep this allocation-free per call.
        // The await resumes on the render thread (where the upload completes), so AddTexture is safe.
        [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))]
        public async System.Threading.Tasks.ValueTask<ITexture> CreateTextureAsync(Rgba32[][] pixels, int width, int height, bool generateMips, FilteringMode filtering, WrapMode wrapping)
        {
            var native = await engine.Backend.CreateTextureAsync(width, height, pixels, generateMips, filtering, wrapping);
            return native == null ? EmptyTexture : AddTexture(native);
        }
        
        public bool SupportsCompressedTextures => engine.Backend.SupportsCompressedTextures;

        [System.Runtime.CompilerServices.AsyncMethodBuilder(typeof(System.Runtime.CompilerServices.PoolingAsyncValueTaskMethodBuilder<>))]
        public async System.Threading.Tasks.ValueTask<ITexture> CreateCompressedTextureAsync(byte[] data, int levels, int width, int height, TextureFormat format, FilteringMode filtering, WrapMode wrapping)
        {
            var native = await engine.Backend.CreateCompressedTextureAsync(width, height, data, levels, format, filtering, wrapping);
            return native == null ? EmptyTexture : AddTexture(native);
        }

        public unsafe ITexture CreateTexture(Rgba32* pixels, int width, int height, bool generateMips)
        {
            var texture = engine.Backend.CreateTexture(width, height, pixels, generateMips);
            return AddTexture(texture);
        }
        
        public ITexture CreateTextureArray(Rgba32[][][] textures, int width, int height)
        {
            var texture = engine.Backend.CreateTextureArray(width, height, textures);
            return AddTexture(texture);
        }
        
        public ITexture CreateRenderTexture(int width, int height, int colorAttachments = 1)
        {
            width = Math.Max(1, width);
            height = Math.Max(1, height);
            var texture = engine.Backend.CreateRenderTexture(width, height, colorAttachments);
            return AddTexture(texture);
        }
        
        public ITexture CreateRenderTextureWithDepth(int width, int height, out ITexture depthTexture, int colorAttachments = 1)
        {
            depthTexture = CreateTexture(null, width, height, TextureFormat.DepthComponent);
            var texture = engine.Backend.CreateRenderTexture(width, height, colorAttachments, GetTextureByHandle(depthTexture.Handle)!);
            return AddTexture(texture);
        }
        
        /// <summary>Depth-only render texture (no color attachments) wrapping an existing depth texture.</summary>
        public ITexture CreateDepthOnlyRenderTexture(ITexture depthTexture)
        {
            var texture = engine.Backend.CreateRenderTexture(depthTexture.Width, depthTexture.Height, 0, GetTextureByHandle(depthTexture.Handle)!);
            return AddTexture(texture);
        }

        public ITexture CreateRenderTextureWithColorAndDepth(int width, int height, out ITexture colorTexture, out ITexture depthTexture, TextureFormat colorFormat = TextureFormat.R8G8B8A8)
        {
            depthTexture = CreateTexture(null, width, height, TextureFormat.DepthComponent);
            colorTexture = CreateTexture(null, width, height, colorFormat);
            var texture = engine.Backend.CreateRenderTexture(GetTextureByHandle(colorTexture.Handle)!, GetTextureByHandle(depthTexture.Handle)!);
            return AddTexture(texture);
        }

        /// <summary>Render texture with no depth, wrapping an existing color texture.</summary>
        internal ITexture CreateColorOnlyRenderTexture(ITexture colorTexture)
        {
            return AddTexture(engine.Backend.CreateRenderTexture(GetTextureByHandle(colorTexture.Handle)!, null));
        }

        public ITexture CreateRenderTexture(ITexture colorTexture, ITexture depthTexture, ITexture colorTexture1)
        {
            var color = ((Texture)colorTexture).NativeTexture ?? throw new ArgumentException("Color texture handle is invalid.");
            var depth = ((Texture)depthTexture).NativeTexture ?? throw new ArgumentException("Depth texture handle is invalid.");
            var color1 =  colorTexture1 != default ? ((Texture)colorTexture1).NativeTexture : null;
            if (color1 != null && (color1.Width != color.Width || color1.Height != color.Height))
                throw new ArgumentException("Color texture and color1 texture must have the same dimensions.");
            if (color.Width != depth.Width || color.Height != depth.Height)
                throw new ArgumentException("Color texture and depth texture must have the same dimensions.");
            var texture = engine.Backend.CreateRenderTexture(color, depth, color1);
            return AddTexture(texture);
        }
        
        public void ScreenshotRenderTexture(ITexture handle, string fileName, int colorAttachmentIndex = 0)
        {
            // the backend writes a correctly oriented (top-down) PNG
            engine.Backend.ScreenshotRenderTexture(((Texture)handle).NativeTexture, fileName, colorAttachmentIndex);
        }

        internal INativeTexture? GetTextureByHandle(TextureHandle handle)
        {
            return ((Texture)this[handle])?.NativeTexture;
        }
        
        public void SetFiltering(ITexture texture, FilteringMode mode)
        {
            ((Texture)texture).NativeTexture.SetFiltering(mode);
        }
        
        public void SetWrapping(ITexture texture, WrapMode mode)
        {
            ((Texture)texture).NativeTexture.SetWrapping(mode);
        }

        public int GetBindlessIndex(ITexture texture, WrapMode? wrapU = null, WrapMode? wrapV = null)
        {
            var slot = engine.Backend.GetBindlessTextureSlot(((Texture)texture).NativeTexture, wrapU, wrapV);
            // Remember slot -> managed texture so tooling (e.g. the material inspector, which only sees
            // an opaque BindlessTextureId in the material data) can resolve a slot back to a previewable
            // texture. Weak so we never keep a texture alive; steady state is a hit with no allocation.
            if (!bindlessReverse.TryGetValue(slot, out var wr))
                bindlessReverse[slot] = new WeakReference<ITexture>(texture);
            else if (!wr.TryGetTarget(out var existing) || !ReferenceEquals(existing, texture))
                wr.SetTarget(texture);
            return slot;
        }

        // slot -> managed texture, maintained by GetBindlessIndex; for tooling/reverse lookup only.
        private readonly Dictionary<int, WeakReference<ITexture>> bindlessReverse = new();

        /// <summary>Resolves a bindless slot index back to its managed texture, or null if the slot was
        /// never registered here or the texture has since been collected. For inspector/debug use.</summary>
        public ITexture? TryGetTextureByBindlessIndex(int index)
        {
            if (bindlessReverse.TryGetValue(index, out var wr) && wr.TryGetTarget(out var tex))
                return tex;
            return null;
        }

        public bool TextureExists(TextureHandle handle)
        {
            return allTextures.Count >= handle.Handle && allTextures[handle.Handle - 1] != null;
        }

        internal void Update()
        {
            List<Texture> toDispose;
            lock (this)
            {
                toDispose = disposeLists[disposeIndex];
                disposeIndex = 1 - disposeIndex;
            }

            foreach (var texture in toDispose)
            {
                DisposeTexture(texture);
            }
            toDispose.Clear();
        }

        internal void AddToDisposeList(Texture texture)
        {
            lock (this)
            {
                if (texture.NativeTexture.NativeHandle == 0)
                    return;
                disposeLists[disposeIndex].Add(texture);
            }
        }
    }
}
