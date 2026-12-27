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
    float flow;           // above 0 the picture doesn't change: two layers of it go over each other instead
    int depthIndex;       // the depth of the scene, for mist
    vec4 mistColor;       // alpha above 0: mist of this color, and the picture says how thick it is
};
layout(std430, set = 1, binding = 0) readonly buffer MaterialDataArray { MaterialData materials[]; };
#define M(field) materials[MATERIAL_INDEX].field

// where in the world is what was drawn at a place of the screen with this depth
vec3 WorldPosFromDepth(float depth, vec2 TexCoord) {
    // native Vulkan depth: stored value is the projection's ndc z in [0,1]; TexCoord is the
    // top-down screen uv (v=0 at top), so ndc y = 1 - 2*TexCoord.y.
    float z = depth;

    vec4 clipSpacePosition = vec4(TexCoord.x * 2.0 - 1.0, 1.0 - 2.0 * TexCoord.y, z, 1.0);
    vec4 viewSpacePosition = projectionInv * clipSpacePosition;

    // Perspective division
    viewSpacePosition /= viewSpacePosition.w;

    vec4 worldSpacePosition = viewInv * viewSpacePosition;

    return worldSpacePosition.xyz;
}

// yards of mist which hide what is behind as much as it can
const float MistFullDepth = 10.0;
// how much of the mist is the same everywhere, the rest is by its picture
const float MistEvenShare = 0.5;

void main()
{
    vec2 uv = WorldPos.xy / M(textureSize);
    vec3 color;
    if (M(flow) > 0)
    {
        float moved = time / 1000.0 * M(flow); // the time is in milliseconds
        vec3 one = SAMPLE_BINDLESS(M(textureIndex), uv + vec2(moved, moved * 0.6)).rgb;
        vec3 other = SAMPLE_BINDLESS(M(textureIndex), uv * 0.77 + vec2(0.37 - moved * 0.7, 0.11 + moved)).rgb;
        // the brighter of the two, so that the picture stays as sharp as it was
        color = mix(max(one, other), (one + other) * 0.5, 0.5);
    }
    else
        color = mix(SAMPLE_BINDLESS(M(textureIndex), uv).rgb, SAMPLE_BINDLESS(M(nextTextureIndex), uv).rgb, M(blend));
    float opacity = M(opacity);
    if (M(mistColor).a > 0)
    {
        // as thick as there is of it between its top and the ground behind, the way the eye looks through it
        vec2 screenPos = vec2(gl_FragCoord.x / screenWidth, gl_FragCoord.y / screenHeight);
        vec3 ground = WorldPosFromDepth(SAMPLE_BINDLESS(M(depthIndex), screenPos).r, screenPos);
        float thickness = clamp(distance(WorldPos.xyz, ground) / MistFullDepth, 0.0, 1.0);
        opacity *= thickness * (MistEvenShare + (1.0 - MistEvenShare) * dot(color, vec3(0.33)));
        color = M(mistColor).rgb;
    }
    FragColor = ApplyFog(vec4(color * M(glow), opacity), WorldPos.xyz);
    FragColor.a = opacity;
}
