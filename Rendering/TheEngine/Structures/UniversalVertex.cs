using System.Runtime.InteropServices;
using TheMaths;

namespace TheEngine.Structures
{
    [StructLayout(LayoutKind.Sequential)]
    public struct UniversalVertex
    {
        public Vector3 position;
        public Vector3 normal;
        public Vector2 uv1;
        public Vector2 uv2;
        public uint color;
        public uint color2;

        public UniversalVertex(UniversalVertex other)
        {
            position = other.position;
            color = other.color;
            color2 = other.color2;
            normal = other.normal;
            uv1 = other.uv1;
            uv2 = other.uv2;
        }
    }
}
