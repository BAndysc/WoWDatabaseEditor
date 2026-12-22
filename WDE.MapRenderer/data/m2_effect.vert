#version 450
#include "../internalShaders/theengine.cginc"

// Vertex-pulled quads of M2 particles and ribbons, built on the CPU in world space. Every quad is
// 4 corners of 3 vec4: [pos.xyz, u], [color], [v, texture (int bits), alpha test, unused].
layout(std430, set = 1, binding = 1) readonly buffer EffectQuads { vec4 quads[]; };

layout(location = 0) out vec4 vColor;
layout(location = 1) out vec2 vUV;
layout(location = 2) flat out int vTexture;
layout(location = 3) flat out float vAlphaTest;

void main()
{
    const int corners[6] = int[6](0, 1, 2, 0, 2, 3);
    int vertex = (gl_VertexIndex / 6) * 4 + corners[gl_VertexIndex % 6];

    vec4 d0 = quads[vertex * 3 + 0];
    vec4 d2 = quads[vertex * 3 + 2];
    vColor = quads[vertex * 3 + 1];
    vUV = vec2(d0.w, d2.x);
    vTexture = floatBitsToInt(d2.y);
    vAlphaTest = d2.z;
    gl_Position = projection * view * vec4(d0.xyz, 1.0);
}
