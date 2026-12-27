#version 450
#include "../internalShaders/theengine.cginc"

// lava, slime and other liquids which are a moving picture; water has its own shader

layout(location = 0) in vec3 ScreenPos;
layout(location = 1) in vec4 WorldPos;
layout(location = 0) out vec4 FragColor;

struct MaterialData
{
    int textureIndex;     // the frame of the picture which is shown now
    int nextTextureIndex; // the one after it
    float blend;          // how far it is from the one to the other
    float opacity;
    float glow;           // above 1 it shines brighter than white
    float textureSize;    // yards which one repeat of the picture covers
    float pad0;
    float pad1;
};
layout(std430, set = 1, binding = 0) readonly buffer MaterialDataArray { MaterialData materials[]; };
#define M(field) materials[MATERIAL_INDEX].field

void main()
{
    vec2 uv = WorldPos.xy / M(textureSize);
    vec3 color = mix(SAMPLE_BINDLESS(M(textureIndex), uv).rgb, SAMPLE_BINDLESS(M(nextTextureIndex), uv).rgb, M(blend));
    FragColor = ApplyFog(vec4(color * M(glow), M(opacity)), WorldPos.xyz);
    FragColor.a = M(opacity);
}
