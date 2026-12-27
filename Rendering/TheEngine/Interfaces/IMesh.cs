using Silk.NET.Vulkan;
using TheEngine.Handles;
using TheEngine.Structures;
using TheMaths;

namespace TheEngine.Interfaces
{
    public interface IMesh
    {
        void SetIndices(ReadOnlySpan<ushort> indices, int submesh);
        void SetSubmeshIndicesRange(int submesh, int start, int length);
        void RebuildIndices();
        /// <summary>Replaces everything in a mesh without submeshes; frames being drawn keep the old contents.</summary>
        void SetGeometry(ReadOnlySpan<UniversalVertex> vertices, ReadOnlySpan<ushort> indices);

        void SetSubmeshCount(int count);
        int IndexCount(int submesh);
        int IndexStart(int submesh);
        int SubmeshCount { get; }
        
        BoundingBox Bounds { get; }

        MeshHandle Handle { get; }
        IndexType IndexType { get; }
        IEnumerable<(Vector4, Vector4, Vector4)> GetFaces(int submesh);
        /// <summary>The place in the world where the ray hits the front of the submesh, the one nearest to the origin</summary>
        bool Raycast(int submesh, in Matrix localToWorld, in Ray ray, Vector3 origin, out Vector3 point);
        void SaveToObj(string path);
    }
}
