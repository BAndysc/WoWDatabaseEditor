#version 450
#include "../internalShaders/theengine.cginc"
// gl_BaseVertexARB: mesh vertices live in a shared pool, so gl_VertexIndex includes the mesh's base vertex
#extension GL_ARB_shader_draw_parameters : require

// Terrain per-tile vertex data now lives in STATIC set-3 global buffers (one big buffer shared by
// all loaded tiles; see ChunkManager + IStaticGlobalBuffer). Each tile's slot start offset is baked
// into its material data (heightsOffset / splatOffset), so the shader indexes [offset + local].
layout(std430, set = 3, binding = 3) readonly buffer heightsNormalBuffer { vec4 heightsNormalData[]; };
#ifndef DEPTH_PASS
layout(std430, set = 3, binding = 4) readonly buffer chunkToSplat { ivec4 chunkToSplatData[]; };
#endif

// Read the per-tile offsets from the material data array. MATERIAL_INDEX is fragment-only in the
// cginc, so resolve it here directly: each terrain tile is its own single-instance batch, so
// INSTANCE_SLOT is its instancing slot. Block names must match so reflection dedups
// against the fragment-stage declarations (same set-1 bindings).
// layout must match lit.frag's MaterialData (this stage only reads heightsOffset/splatOffset).
struct MaterialData { int showGrid; int heightsOffset; int splatOffset; int splatTexIndex; int holesTexIndex; int padding0; int padding1; int padding2; };
layout(std430, set = 1, binding = 0) readonly buffer MaterialDataArray { MaterialData materials[]; };
layout(std430, set = 1, binding = 16) readonly buffer InstancingMaterialIndex { int materialIndices[]; };
#define LIT_MATERIAL_INDEX max(materialIndices[INSTANCE_SLOT], 0)

// TexCoord + ChunkId are needed by the depth pass too (terrain hole lookup); the rest is forward-only.
#ifndef SOLID_DEPTH_PASS
layout(location = 1) out vec4 TexCoord;
layout(location = 5) flat out int ChunkId;
#endif
#ifndef DEPTH_PASS
layout(location = 0) out vec4 Color;
layout(location = 2) out vec4 WorldPos;
layout(location = 3) flat out ivec4 SplatId;
layout(location = 4) out vec4 Normal;
layout(location = 6) flat out ivec4 HeightId;
layout(location = 7) flat out vec4 HeightScale;
layout(location = 8) flat out vec4 HeightOffset;
#endif

// the color painted on the ground which changes nothing
const float NEUTRAL_COLOR = 127.0;

void main()
{
    VERTEX_SETUP_INSTANCING;

    int matIdx = LIT_MATERIAL_INDEX;
    // the per-vertex terrain data is indexed by the vertex's position within its tile mesh
    int localVertex = gl_VertexIndex - gl_BaseVertexARB;
    vec4 normalHeight = heightsNormalData[materials[matIdx].heightsOffset + localVertex];
#ifndef SOLID_DEPTH_PASS
    ChunkId = localVertex / 145;
#endif

    // the terrain height offset must be applied in every pass so the depth matches the forward pass
    vec4 worldPos = model * vec4(position.xyz + vec3(0.0, 0.0, normalHeight.w), 1.0);
    gl_Position = projection * view * worldPos;
#ifndef SOLID_DEPTH_PASS
    TexCoord = vec4(uv1, 0.0, 0.0);
#endif
#ifndef DEPTH_PASS
    // four elements for a chunk: textures of the layers, their height textures, and how much the heights count
    int splat = materials[matIdx].splatOffset + ChunkId * 4;
    SplatId = chunkToSplatData[splat];
    HeightId = chunkToSplatData[splat + 1];
    HeightScale = intBitsToFloat(chunkToSplatData[splat + 2]);
    HeightOffset = intBitsToFloat(chunkToSplatData[splat + 3]);
    // the ground never faces down: the third coordinate of the normal follows from the two others,
    // its place has the painted color, a byte for each of red, green and blue
    vec2 normalXY = normalHeight.xy;
    Normal = vec4(normalize(vec3(normalXY, sqrt(max(1.0 - dot(normalXY, normalXY), 0.0001)))), 1.0);
    float packedColor = normalHeight.z;
    vec3 painted = vec3(mod(packedColor, 256.0), mod(floor(packedColor / 256.0), 256.0), floor(packedColor / 65536.0));
    WorldPos = worldPos;
    Color = vec4(painted / NEUTRAL_COLOR, 1.0);
#endif
}
