#version 450
#include "../internalShaders/theengine.cginc"

layout(std430, set = 3, binding = 0) readonly buffer boneMatrices { mat4 boneMatricesData[]; };
layout(std430, set = 3, binding = 1) readonly buffer vertexColors { vec4 vertexColorsData[]; };
layout(std430, set = 3, binding = 2) readonly buffer textureTransforms { mat4 textureTransformsData[]; };

layout(std430, set = 1, binding = 16) readonly buffer InstancingMaterialIndex { int materialIndices[]; };

struct MaterialData
{
    float alphaTest;
    float notSupported;
    float highlight;
    int unlit;
    int pixel_shader;
    int translucent;
    int texture1Index;
    int texture2Index;
    int texture3Index;
    int texture4Index;
    int uvSources;
    int flags;
    vec4 mesh_color;
};
layout(std430, set = 1, binding = 0) readonly buffer MaterialDataArray { MaterialData materials[]; };

#define FLAG_SKY 2
#define FLAG_EDGE_FADE 8

// where the coordinates of a texture come from, 2 bits per texture in uvSources
#define UV_FIRST_SET 0
#define UV_SECOND_SET 1
#define UV_ENVIRONMENT 2
#define UV_SAME_AS_FIRST 3

// TexCoord/TexCoord2/VertexColor feed the combiner that produces the cutout alpha, so the depth
// pass needs them too; the rest is forward-only.
#ifndef SOLID_DEPTH_PASS
layout(location = 1) out vec2 TexCoord;
layout(location = 2) out vec2 TexCoord2;
layout(location = 6) out vec4 VertexColor;
layout(location = 8) out vec2 TexCoord3;
layout(location = 9) flat out vec4 TextureWeights;
#endif
#ifndef DEPTH_PASS
layout(location = 0) out vec4 Color;
layout(location = 3) out vec4 WorldPos;
layout(location = 4) out vec4 SplatId;
layout(location = 5) out vec3 Normal;
layout(location = 7) flat out int instanceID;
#endif

// reflection of the surface seen from the camera, as a place on a picture of a mirror ball
vec2 EnvironmentCoordinates(vec3 worldPos, vec3 worldNormal)
{
    vec3 viewPos = normalize((view * vec4(worldPos, 1.0)).xyz);
    vec3 r = reflect(viewPos, normalize(mat3(view) * worldNormal));
    float m = 2.0 * sqrt(max(r.x * r.x + r.y * r.y + (r.z + 1.0) * (r.z + 1.0), 0.0001));
    return vec2(0.5 + r.x / m, 0.5 - r.y / m);
}

// how much the surface faces the camera: round things (clouds, steam) have no visible outline
float EdgeFade(vec3 worldPos, vec3 worldNormal)
{
    float facing = clamp(dot(normalize(cameraPos.xyz - worldPos), worldNormal), 0.0, 1.0);
    return clamp(2.7 * facing * facing - 0.4, 0.0, 1.0);
}

vec2 Coordinates(int source, mat4 movement, vec2 environment, vec2 first)
{
    if (source == UV_ENVIRONMENT)
        return environment;
    if (source == UV_SAME_AS_FIRST)
        return first;
    return (movement * vec4(source == UV_SECOND_SET ? uv2 : uv1, 0.0, 1.0)).xy;
}

void main()
{
    VERTEX_SETUP_INSTANCING;

#ifndef SOLID_DEPTH_PASS
    // upper-bound the indices too (see boneCount note below): Metal won't catch an overrun.
    // two values per color slot: the tint and the weights of the batch's textures
    bool hasColor = drawDataX >= 0 && drawDataX + 1 < vertexColorsData.length();
    VertexColor = hasColor ? vertexColorsData[drawDataX] : vec4(1.0);
    TextureWeights = hasColor ? vertexColorsData[drawDataX + 1] : vec4(1.0);

    mat4 textureTransformsArray[2];
    int textureTransformCount = textureTransformsData.length();
    for (int i = 0; i < 2; i++)
    {
        int textureTransformIndex = i == 0 ? drawDataY : drawDataZ;
        if (textureTransformIndex >= 0 && textureTransformIndex < textureTransformCount)
        {
            textureTransformsArray[i] = textureTransformsData[textureTransformIndex];
        }
        else
        {
            textureTransformsArray[i] = mat4(1.0);
        }
    }

#endif

    int boneIndices[4];
    boneIndices[0] = int(color2.x * 255.0);
    boneIndices[1] = int(color2.y * 255.0);
    boneIndices[2] = int(color2.z * 255.0);
    boneIndices[3] = int(color2.w * 255.0);
    vec4 boneWeights = color;

    // clamp into the bound buffer: MoltenVK/Metal has no robustBufferAccess, so an index past
    // boneMatricesData (bad model data, or a model with no bones) is a hard GPU page fault.
    // boneCount == 0 (the 4-byte dummy SSBO is bound for an M2 with no/unbound bone buffer) MUST be
    // handled explicitly: clamp(x, 0, boneCount - 1) becomes clamp(x, 0, -1) == -1, i.e. a negative
    // read boneMatricesData[-1] - a backward OOB GPU page fault. Guard it like vertexColors/textureTransforms.
    int boneCount = boneMatricesData.length();
    mat4 boneMatricesArray[4];
    for (int i = 0; i < 4; i++)
    {
        boneMatricesArray[i] = boneCount > 0
            ? boneMatricesData[clamp(drawDataW + boneIndices[i], 0, boneCount - 1)]
            : mat4(1.0);
    }

    mat4 boneTransform = boneMatricesArray[0] * boneWeights[0] + boneMatricesArray[1] * boneWeights[1] + boneMatricesArray[2] * boneWeights[2] + boneMatricesArray[3] * boneWeights[3];

    // identical skinned clip position in every pass so the depth pass matches the forward pass
    vec4 worldPos = model * (boneTransform * vec4(position.xyz, 1.0));
    gl_Position = projection * view * worldPos;
#ifndef SOLID_DEPTH_PASS
    vec3 worldNormal = mat3(transpose(inverseModel)) * (mat3(boneTransform) * normal.xyz);
    worldNormal /= max(length(worldNormal), 0.0001);
    int materialIndex = max(materialIndices[instanceSlot], 0);
    int uvSources = materials[materialIndex].uvSources;
    if ((materials[materialIndex].flags & FLAG_SKY) != 0)
        gl_Position.z = gl_Position.w; // farther than everything
    if (VertexColor.a < 0.0001)
        gl_Position = vec4(2.0, 2.0, 2.0, 1.0); // hidden by its animation
    if ((materials[materialIndex].flags & FLAG_EDGE_FADE) != 0)
        VertexColor.a *= EdgeFade(worldPos.xyz, worldNormal);

    vec2 environment = EnvironmentCoordinates(worldPos.xyz, worldNormal);
    TexCoord = Coordinates(uvSources & 3, textureTransformsArray[0], environment, vec2(0.0));
    TexCoord2 = Coordinates((uvSources >> 2) & 3, textureTransformsArray[1], environment, TexCoord);
    TexCoord3 = Coordinates((uvSources >> 4) & 3, textureTransformsArray[1], environment, TexCoord);
#endif
#ifndef DEPTH_PASS
    instanceID = INSTANCE_SLOT;
    WorldPos = worldPos;
    Color = vec4(boneIndices[0] / 255.0, boneIndices[1] / 255.0, boneIndices[2] / 255.0, boneIndices[3] / 255.0);
    Normal = worldNormal;
#endif
}
