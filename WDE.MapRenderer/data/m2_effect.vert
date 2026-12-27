#version 450
#include "../internalShaders/theengine.cginc"

// Vertex-pulled quads of M2 particles and ribbons, built on the CPU in world space. Every quad is
// 4 corners of 4 vec4: [pos.xyz, u], [color], [v, texture (int bits), alpha test, what the layers do (int bits)],
// [second texture + 1, third texture + 1 (int bits, 0 = none), uv on the second, uv on the third (0 to 16 in 16 bits)].
layout(std430, set = 1, binding = 1) readonly buffer EffectQuads { vec4 quads[]; };

layout(location = 0) out vec4 vColor;
layout(location = 1) out vec2 vUV;
layout(location = 2) flat out int vTexture;
layout(location = 3) flat out float vAlphaTest;
layout(location = 4) flat out ivec2 vMoreTextures;
layout(location = 5) out vec4 vMoreUV;
layout(location = 6) flat out int vLayers;

void main()
{
    const int corners[6] = int[6](0, 1, 2, 0, 2, 3);
    int corner = corners[gl_VertexIndex % 6];
    int vertex = (gl_VertexIndex / 6) * 4 + corner;

    vec4 d0 = quads[vertex * 4 + 0];
    vec4 d2 = quads[vertex * 4 + 2];
    vec4 d3 = quads[vertex * 4 + 3];
    vColor = quads[vertex * 4 + 1];
    vMoreTextures = ivec2(floatBitsToInt(d3.x), floatBitsToInt(d3.y)) - 1;
    vMoreUV = vec4(unpackUnorm2x16(floatBitsToUint(d3.z)), unpackUnorm2x16(floatBitsToUint(d3.w))) * 16.0;
    vLayers = floatBitsToInt(d2.w);
    vUV = vec2(d0.w, d2.x);
    vTexture = floatBitsToInt(d2.y);
    vAlphaTest = d2.z;
    gl_Position = projection * view * vec4(d0.xyz, 1.0);
}
