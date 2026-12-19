using System.Runtime.InteropServices;
using TheMaths;

namespace TheEngine.Structures
{
    /// <summary>Push constants of internalShaders/gpu_cull.comp (layout must match the shader block).</summary>
    [StructLayout(LayoutKind.Sequential, Pack = 1)]
    internal struct GpuCullPushConstants
    {
        public Vector4 CameraShadowDist; // xyz = camera position, w = shadow distance
        public uint Mode;                // 0 = reset the commands, 1 = cull
        public uint Count;               // threads: viewCount * drawCount (reset) or slot count (cull)
        public uint DrawCount;
        public uint ViewCount;
        public uint MemberCount;
        public uint SegmentCount;        // compaction segments (mode 2), 0 = no compaction
        public float ViewDistanceSq;     // camera ViewDistanceModifier squared
        private uint padding0;           // std430: the vec4 below starts at a 16-byte boundary
        public Vector4 CascadeMinCasterRadius; // per cascade (x..w = views 1..4): smallest caster radius drawn
    }
}
