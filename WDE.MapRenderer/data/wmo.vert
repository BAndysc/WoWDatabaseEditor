#version 450
#include "../internalShaders/theengine.cginc"

layout(location = 1) out vec2 TexCoord;
#ifndef DEPTH_PASS
layout(location = 0) out vec4 Color;
layout(location = 2) out vec2 TexCoord2;
layout(location = 3) out vec4 WorldPos;
layout(location = 4) out vec4 SplatId;
layout(location = 5) out vec3 Normal;
layout(location = 6) flat out int instanceID;
layout(location = 7) out vec2 TexCoord3;
layout(location = 8) out vec4 Color2;

struct MaterialData
{
    float alphaTest;
    float notSupported;
    int shader_id;
    int unlit;
    int brightAtNight;
    int interior;
    int translucent;
    int texture1Index;
    int texture2Index;
    int texture3Index;
    int vertex_shader;
    int wmo_pad3;
};
layout(std430, set = 1, binding = 16) readonly buffer InstancingMaterialIndex { int materialIndices[]; };
layout(std430, set = 1, binding = 0) readonly buffer MaterialDataArray { MaterialData materials[]; };

// how often the texture which lies on the ground repeats, per yard
const float TERRAIN_TEXTURE_SCALE = 0.24;

// where a mirror ball would show what is reflected
vec2 sphereMap(vec3 viewPos, vec3 viewNormal)
{
    vec3 reflected = reflect(normalize(viewPos), viewNormal);
    reflected.z += 1.0;
    return normalize(reflected).xy * 0.5 + vec2(0.5);
}
#endif

void main()
{
    VERTEX_SETUP_INSTANCING;

    vec4 worldPos = model * vec4(position.xyz, 1.0);
    gl_Position = projection * view * worldPos;
    TexCoord = uv1;
#ifndef DEPTH_PASS
    instanceID = INSTANCE_SLOT;
    WorldPos = worldPos;
    Color = color;
    Color2 = color2;
    TexCoord2 = uv2;
    TexCoord3 = uv2;
    // the names are those of WmoVertexShader
    int shader = materials[max(materialIndices[instanceSlot], 0)].vertex_shader;
    if (shader != 0)
    {
        vec3 viewPos = (view * worldPos).xyz;
        vec3 viewNormal = normalize(mat3(view) * mat3(transpose(inverseModel)) * normal.xyz);
        if (shader == 1) // Reflection
            TexCoord2 = reflect(normalize(viewPos), viewNormal).xy;
        else if (shader == 2) // ReflectionAndSecondSet
            TexCoord2 = sphereMap(viewPos, viewNormal);
        else if (shader == 3) // Terrain
            TexCoord2 = viewPos.xy * TERRAIN_TEXTURE_SCALE;
        else if (shader == 4) // ThirdReflection
            TexCoord3 = sphereMap(viewPos, viewNormal);
    }
    Normal = mat3(transpose(inverseModel)) * normalize(normal.xyz);
#endif
}
