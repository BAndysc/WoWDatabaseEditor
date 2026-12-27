using System.Runtime.CompilerServices;
using TheEngine.Resources;
using TheEngine.Entities;
using TheEngine.Handles;
using TheEngine.Interfaces;

namespace TheEngine.Managers
{
    /// <summary>Per-material-struct-type persistent SSBO: one row per Material&lt;T&gt; instance, indexed by
    /// Material.MaterialArrayIndex and re-packed/uploaded once per frame by MaterialManager.Update().</summary>
    internal class MaterialTypeArray : IDisposable
    {
        // slot-addressed: a disposed material's row is nulled and recycled via freeSlots, so
        // per-instance material clones (created/destroyed with world objects) don't grow the
        // SSBO (and the per-frame repack) forever.
        // Weak: a row doesn't keep its material. The ones which draw with a material hold it (MeshRenderer has a
        // reference of its own), and a material which nobody holds gives its row back (Material<T> has a
        // finalizer). Held here for good, every material ever made stayed, and with it the textures it keeps:
        // after enough of the world was seen there was no place left for a texture.
        private readonly List<WeakReference<Material>?> materials = new();
        private readonly Stack<int> freeSlots = new();
        private readonly int stride;
        private readonly INativeBuffer<byte> buffer;
        private byte[] scratch = Array.Empty<byte>();
        private int scratchBytes; // how much of scratch is in use
        // rows to look at in the next Repack; materials can be written on other threads
        private readonly object dirtyLock = new();
        private List<int> dirtyRows = new();
        private List<int> repackedRows = new();

        public INativeBuffer Buffer => buffer;

        public MaterialTypeArray(Engine engine, int stride)
        {
            this.stride = stride;
            buffer = engine.CreateBuffer<byte>(BufferTypeEnum.StructuredBuffer, Math.Max(stride, 16));
        }

        public void Dispose() => buffer.Dispose();

        /// <summary>How many rows are taken</summary>
        public int Count => materials.Count - freeSlots.Count;

        public int Add(Material material)
        {
            if (freeSlots.TryPop(out var freeIndex))
                materials[freeIndex] = material.Self;
            else
            {
                freeIndex = materials.Count;
                materials.Add(material.Self);
            }
            MarkDirty(freeIndex);
            return freeIndex;
        }

        public void MarkDirty(int index)
        {
            if (index < 0)
                return;
            lock (dirtyLock)
                dirtyRows.Add(index);
        }

        public void Remove(Material material)
        {
            int index = material.MaterialArrayIndex;
            // by the reference, not by its target: the target of a material which was collected is gone
            if (index < 0 || index >= materials.Count || material.Self == null || !ReferenceEquals(materials[index], material.Self))
                return;
            materials[index] = null;
            freeSlots.Push(index);
            MarkDirty(index);
        }

        public void Repack()
        {
            int totalBytes = materials.Count * stride;
            if (totalBytes == 0)
                return;

            lock (dirtyLock)
            {
                if (dirtyRows.Count == 0)
                    return;
                (dirtyRows, repackedRows) = (repackedRows, dirtyRows);
            }

            // scratch mirrors what the GPU buffer holds; some materials are set to the same data again and
            // again, so upload only when a row is really different
            bool changed = false;
            if (scratchBytes != totalBytes)
            {
                // with room to spare: while a map loads there are more materials in almost every frame, and an
                // array of the exact size was megabytes made again each time
                if (scratch.Length < totalBytes)
                    Array.Resize(ref scratch, Math.Max(totalBytes, scratch.Length * 2));
                else if (totalBytes < scratchBytes)
                    scratch.AsSpan(totalBytes, scratchBytes - totalBytes).Clear();
                scratchBytes = totalBytes;
                changed = true;
            }

            foreach (int i in repackedRows)
            {
                var row = scratch.AsSpan(i * stride, stride);
                if (materials[i] is { } reference && reference.TryGetTarget(out var material))
                {
                    material.DataDirty = false; // before the copy: a write during it marks the row again
                    var data = material.MaterialDataBytes;
                    if (!data.SequenceEqual(row))
                    {
                        data.CopyTo(row);
                        changed = true;
                    }
                }
                else if (row.IndexOfAnyExcept((byte)0) >= 0)
                {
                    row.Clear();
                    changed = true;
                }
            }

            repackedRows.Clear();
            if (changed)
                buffer.UpdateBuffer(scratch.AsSpan(0, scratchBytes));
        }
    }

    internal class MaterialManager : IMaterialManager, IDisposable
    {
        private Engine engine;
        // by the handle; null = a material which is gone (a handle is never given twice)
        private List<WeakReference<Material>?> materials = new();
        private Dictionary<Type, MaterialTypeArray> typeArrays = new();

        public MaterialManager(Engine engine)
        {
            this.engine = engine;
        }

        public Material CreateMaterial(Pipeline pipeline)
        {
            var m = new Material(engine, pipeline, new MaterialHandle(materials.Count));
            materials.Add(new WeakReference<Material>(m));
            return m;
        }

        public Material<T> CreateMaterial<T>(Pipeline pipeline) where T : unmanaged
        {
            var m = new Material<T>(engine, pipeline, new MaterialHandle(materials.Count));
            m.Self = new WeakReference<Material>(m);

            if (!typeArrays.TryGetValue(m.GetType(), out var typeArray))
                typeArrays[m.GetType()] = typeArray = new MaterialTypeArray(engine, Unsafe.SizeOf<T>());
            m.MaterialArrayIndex = typeArray.Add(m);
            m.TypeArray = typeArray;
            // bound directly at set 1 binding 0 (see VulkanCommandList.BindMaterialResources); no-op for
            // shaders that don't declare a MaterialDataArray SSBO (nothing resolves binding 0 then).
            // Lives on the pipeline (shared by all materials of this type); a pipeline never carries two
            // different material struct types, so this is idempotent.
            System.Diagnostics.Debug.Assert(m.Pipeline.MaterialArrayBuffer == null || ReferenceEquals(m.Pipeline.MaterialArrayBuffer, typeArray.Buffer),
                "one pipeline used with two different material struct types");
            m.Pipeline.MaterialArrayBuffer = typeArray.Buffer;

            materials.Add(m.Self);
            return m;
        }

        public Material<T> CloneMaterial<T>(Material<T> source) where T : unmanaged
        {
            var clone = CreateMaterial<T>(source.Pipeline);
            var data = source.MaterialData;
            clone.SetMaterialData(ref data);
            clone.CopyKeepAlivesFrom(source);
            return clone;
        }

        // bumped when a material stops being drawable (MaterialArrayIndex reset): caches of material indices revalidate
        internal static int Version;

        public void DisposeMaterial(Material material)
        {
            Interlocked.Increment(ref Version);
            ReleaseRow(material);
        }

        private void ReleaseRow(Material material)
        {
            if (material.MaterialArrayIndex >= 0 && typeArrays.TryGetValue(material.GetType(), out var typeArray))
                typeArray.Remove(material);
            material.MaterialArrayIndex = -1;
            material.TypeArray = null;
        }

        // materials which nobody holds any more, from the finalizer thread
        private readonly object collectedLock = new();
        private List<Material> collected = new();
        private List<Material> collectedInWork = new();
        private volatile bool hasCollected;
        private volatile bool disposed;

        /// <summary>Called by the finalizer of a material: its row is given back in the next frame.</summary>
        internal void AddCollected(Material material)
        {
            if (disposed)
                return;
            lock (collectedLock)
                collected.Add(material);
            hasCollected = true;
        }

        private void ReleaseCollected()
        {
            if (!hasCollected)
                return;
            lock (collectedLock)
            {
                (collected, collectedInWork) = (collectedInWork, collected);
                hasCollected = false;
            }
            // nobody draws with them (who draws with a material holds it): no need to tell the caches of indices
            foreach (var material in collectedInWork)
            {
                ReleaseRow(material);
                // the weak reference goes too: each is a handle of the GC, and one is made for every object
                // which comes into view
                // (only its own: one whose making failed half way was never put here, and its handle is another's)
                int handle = material.Handle.Handle;
                if (material.Self != null && (uint)handle < (uint)materials.Count && ReferenceEquals(materials[handle], material.Self))
                    materials[handle] = null;
                material.Self = null;
            }
            collectedInWork.Clear();
        }

        /// <summary>How many materials have a row in the buffers of their types</summary>
        public int RowsInUse
        {
            get
            {
                int count = 0;
                foreach (var typeArray in typeArrays.Values)
                    count += typeArray.Count;
                return count;
            }
        }

        /// <summary>Re-packs and re-uploads every per-type MaterialData SSBO from each material's current bytes.
        /// Called once per frame; no-op on backends without bindless support (GL doesn't use these SSBOs).</summary>
        public void Update()
        {
            ReleaseCollected();
            foreach (var typeArray in typeArrays.Values)
                typeArray.Repack();
            engine.statsManager.Materials = RowsInUse;
        }

        /// <summary>The persistent per-type MaterialData SSBO that <paramref name="material"/>'s row lives in, or null
        /// if the material's struct type has no registered array (e.g. bindless not supported).</summary>
        public INativeBuffer? GetTypeBuffer(Material material)
        {
            return typeArrays.TryGetValue(material.GetType(), out var typeArray) ? typeArray.Buffer : null;
        }

        public void Dispose()
        {
            disposed = true;
            foreach (var typeArray in typeArrays.Values)
                typeArray.Dispose();
            typeArrays.Clear();
            materials.Clear();
            materials = null!;
        }

        public Material GetMaterialByHandle(MaterialHandle handle)
        {
            if (materials[handle.Handle] is { } reference && reference.TryGetTarget(out var material))
            {
                return material;
            }
            return null!; // nobody holds the material any more: the handle is stale
        }

    }
}
