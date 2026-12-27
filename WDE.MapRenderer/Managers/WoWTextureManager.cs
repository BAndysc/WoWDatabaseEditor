using System.Diagnostics;
using SixLabors.ImageSharp.PixelFormats;
using TheEngine.Resources;
using TheEngine;
using TheEngine.Handles;
using TheEngine.Interfaces;
using TheEngine.Utils;
using WDE.MpqReader.Structures;

namespace WDE.MapRenderer.Managers
{
    public class WoWTextureManager : System.IDisposable
    {
        private readonly ITextureManager textureManager;
        private readonly IGameFiles gameFiles;
        private readonly IGameContext gameContext;
        private readonly Engine engine;
        private Dictionary<FileId, WeakReference<ITexture>?> texts = new();
        private readonly Dictionary<FileId, Task<ITexture?>> textsCurrentlyLoaded = new();

        /// <summary>In place of a texture which could not be found: red, so that it is seen</summary>
        public ITexture EmptyTexture { get; }
        /// <summary>For what has no texture by design, e.g. the ground under a dungeon which nobody is to see</summary>
        public ITexture UntexturedTexture { get; }
        /// <summary>For a layer which is not there: black and see-through, it adds nothing</summary>
        public ITexture NoTexture { get; }
        
        private const byte UntexturedGray = 40;

        public WoWTextureManager(ITextureManager textureManager,
            IGameFiles gameFiles,
            IGameContext gameContext,
            Engine engine)
        {
            this.textureManager = textureManager;
            this.gameFiles = gameFiles;
            this.gameContext = gameContext;
            this.engine = engine;
            EmptyTexture = textureManager.CreateTexture(
                    new[] { new Rgba32[] { new(255, 0, 0, 255) } }, 1, 1, false);
            NoTexture = textureManager.CreateTexture(
                    new[] { new Rgba32[] { new(0, 0, 0, 0) } }, 1, 1, false);
            UntexturedTexture = textureManager.CreateTexture(
                    new[] { new Rgba32[] { new(UntexturedGray, UntexturedGray, UntexturedGray, 255) } }, 1, 1, false);
        }

        /// <param name="optional">the texture doesn't have to be there: nothing is said when it is not</param>
        public async ValueTask<ITexture> GetTexture(FileId? texturePath, bool optional = false)
        {
            if (!texturePath.HasValue)
            {
                return EmptyTexture;
            }
            
            if (texts.TryGetValue(texturePath.Value, out var t))
            {
                if (t.TryGetTarget(out var target))
                    return target;
                texts.Remove(texturePath.Value);
            }

            // many models which load at the same time share textures: each is read once
            if (textsCurrentlyLoaded.TryGetValue(texturePath.Value, out var loadInProgress))
                return await loadInProgress ?? EmptyTexture;

            // (who waits goes on in the queue of the frame, not all at once: a texture can be of dozens of models)
            var completion = new TaskCompletionSource<ITexture?>(TaskCreationOptions.RunContinuationsAsynchronously);
            textsCurrentlyLoaded[texturePath.Value] = completion.Task;
            using var guard = new LoadInProgress<FileId, ITexture>(textsCurrentlyLoaded, texturePath.Value, completion);

            ITexture text;
            try
            {
                text = await InternalLoadTexture(texturePath.Value, optional) ?? EmptyTexture;
            }
            catch
            {
                await engine.EnterGameLoop; // the throw may have happened on the thread pool
                throw;
            }
            texts[texturePath.Value] = new WeakReference<ITexture>(text);
            textsCurrentlyLoaded.Remove(texturePath.Value);
            completion.SetResult(text);
            return text;
        }

        /// <summary>Models say for each of their textures if it repeats or ends at its edges</summary>
        public int GetBindlessIndex(ITexture texture, M2Texture.Flags flags)
        {
            return textureManager.GetBindlessIndex(texture,
                (flags & M2Texture.Flags.TextureWrapX) != 0 ? WrapMode.Repeat : WrapMode.ClampToEdge,
                (flags & M2Texture.Flags.TextureWrapY) != 0 ? WrapMode.Repeat : WrapMode.ClampToEdge);
        }

        private async ValueTask<ITexture?> InternalLoadTexture(FileId texturePath, bool optional)
        {
            var bytes = await gameFiles.ReadFileInBackground(texturePath, optional).ConfigureAwait(false);
            if (bytes == null)
            {
                await engine.EnterGameLoop;
                return null;
            }

            await engine.EnterThreadPool;
            BLP? blp = null;
            try
            {
                blp = new BLP(bytes.AsArray(), 0, bytes.Length, maxSize, textureManager.SupportsCompressedTextures);
            }
            catch (Exception e)
            {
                // a corrupt/unknown-format BLP must degrade to the fallback texture - throwing here
                // propagates into chunk loading (ChunkManager.LoadChunkImpl) and leaves its
                // chunkLoading task forever incomplete, wedging the whole map load
                Console.WriteLine($"Invalid BLP file {texturePath}: {e.Message}");
            }
            finally
            {
                bytes.Dispose();
            }

            if (blp == null)
            {
                // the success path resumes the caller on the engine thread (via CreateTextureAsync),
                // so the failure path must too - GetTexture writes the cache dictionary right after
                await engine.EnterGameLoop;
                return null;
            }

            return await CreateTexture(blp, WrapMode.Repeat);
        }

        /// <summary>The texture of a file which was read, on any thread</summary>
        public async ValueTask<ITexture> CreateTexture(BLP blp, WrapMode wrapping)
        {
            // GPU upload runs async on the transfer queue and the ValueTask completes on the render thread
            if (blp.CompressedData != null)
            {
                var format = blp.CompressedFormat switch
                {
                    DXTDecompression.DXTFlags.DXT1 => TextureFormat.BC1,
                    DXTDecompression.DXTFlags.DXT3 => TextureFormat.BC2,
                    _ => TextureFormat.BC3
                };
                return await textureManager.CreateCompressedTextureAsync(blp.CompressedData, blp.CompressedLevels, (int)blp.RealWidth, (int)blp.RealHeight,
                    format, FilteringMode.Linear, wrapping);
            }
            var generateMips = blp.Header.Mips == BLP.MipmapLevelAndFlagType.MipsNone;
            return await textureManager.CreateTextureAsync(blp.Data, (int)blp.RealWidth, (int)blp.RealHeight, generateMips,
                FilteringMode.Linear, wrapping);
        }

        public void Dispose()
        {
            textureManager.DisposeTexture(EmptyTexture);
            foreach (var tex in texts.Values)
            {
                if (tex.TryGetTarget(out var target))
                    textureManager.DisposeTexture(target);
            }
            texts.Clear();
        }

        public void SetQuality(int quality)
        {
            quality = Math.Clamp(quality, 0, 9);
            maxSize = maxSizes[quality];
        }

        private int maxSize;
        private int[] maxSizes = new[] { 0, 1024, 512, 256, 128, 64, 32, 16, 8, 4 };
    }
}