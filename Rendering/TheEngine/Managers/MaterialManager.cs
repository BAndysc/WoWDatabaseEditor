using System.Runtime.CompilerServices;
using TheEngine.Resources;
using TheEngine.Entities;
using TheEngine.Handles;
using TheEngine.Interfaces;

namespace TheEngine.Managers
{
    /// <summary>Per-material-struct-type persistent SSBO: one row per Material&lt;T&gt; instance, indexed by
    /// Material.MaterialArrayIndex and re-packed/uploaded once per frame by MaterialManager.Update().</summary>
    internal class MaterialTypeArray
    {
        // slot-addressed: a disposed material's row is nulled and recycled via freeSlots, so
        // per-instance material clones (created/destroyed with world objects) don't grow the
        // SSBO (and the per-frame repack) forever.
        private readonly List<Material?> materials = new();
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

        public int Add(Material material)
        {
            if (freeSlots.TryPop(out var freeIndex))
                materials[freeIndex] = material;
            else
            {
                freeIndex = materials.Count;
                materials.Add(material);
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
            if (index < 0 || index >= materials.Count || !ReferenceEquals(materials[index], material))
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
                if (materials[i] is { } material)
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
        private List<WeakReference<Material>> materials = new();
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

            materials.Add(new WeakReference<Material>(m));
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
            if (material.MaterialArrayIndex >= 0 && typeArrays.TryGetValue(material.GetType(), out var typeArray))
                typeArray.Remove(material);
            material.MaterialArrayIndex = -1;
            material.TypeArray = null;
        }

        /// <summary>Re-packs and re-uploads every per-type MaterialData SSBO from each material's current bytes.
        /// Called once per frame; no-op on backends without bindless support (GL doesn't use these SSBOs).</summary>
        public void Update()
        {
            foreach (var typeArray in typeArrays.Values)
                typeArray.Repack();
        }

        /// <summary>The persistent per-type MaterialData SSBO that <paramref name="material"/>'s row lives in, or null
        /// if the material's struct type has no registered array (e.g. bindless not supported).</summary>
        public INativeBuffer? GetTypeBuffer(Material material)
        {
            return typeArrays.TryGetValue(material.GetType(), out var typeArray) ? typeArray.Buffer : null;
        }

        public void Dispose()
        {
            materials.Clear();
            materials = null!;
        }

        public Material GetMaterialByHandle(MaterialHandle handle)
        {
            if (materials[handle.Handle].TryGetTarget(out var material))
            {
                return material;
            }
            return null!; // nobody holds the material any more: the handle is stale
        }

    }
}
