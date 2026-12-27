#version 450
#include "../internalShaders/theengine.cginc"

// Vertex-pulled quads of M2 particles and ribbons, built on the CPU in world space. Every quad is
// 4 corners of 4 vec4: [pos.xyz, u], [color], [v, texture (int bits), alpha test, unused],
// [second texture + 1, third texture + 1 (int bits, 0 = none), unused, unused]. The second and the third
// texture lie over the whole quad, whatever cell of the first one the quad shows.
layout(std430, set = 1, binding = 1) readonly buffer EffectQuads { vec4 quads[]; };

layout(location = 0) out vec4 vColor;
layout(location = 1) out vec2 vUV;
layout(location = 2) flat out int vTexture;
layout(location = 3) flat out float vAlphaTest;
layout(location = 4) flat out ivec2 vMoreTextures;
layout(location = 5) out vec2 vWholeUV;

void main()
{
    const int corners[6] = int[6](0, 1, 2, 0, 2, 3);
    const vec2 wholeUV[4] = vec2[4](vec2(0.0, 1.0), vec2(1.0, 1.0), vec2(1.0, 0.0), vec2(0.0, 0.0));
    int corner = corners[gl_VertexIndex % 6];
    int vertex = (gl_VertexIndex / 6) * 4 + corner;

    vec4 d0 = quads[vertex * 4 + 0];
    vec4 d2 = quads[vertex * 4 + 2];
    vec4 d3 = quads[vertex * 4 + 3];
    vColor = quads[vertex * 4 + 1];
    vMoreTextures = ivec2(floatBitsToInt(d3.x), floatBitsToInt(d3.y)) - 1;
    vWholeUV = wholeUV[corner];
    vUV = vec2(d0.w, d2.x);
    vTexture = floatBitsToInt(d2.y);
    vAlphaTest = d2.z;
    gl_Position = projection * view * vec4(d0.xyz, 1.0);
}
