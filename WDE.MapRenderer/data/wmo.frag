#version 450
#include "../internalShaders/theengine.cginc"

layout(location = 1) in vec2 TexCoord;
#ifndef DEPTH_PASS
layout(location = 0) in vec4 Color;
layout(location = 2) in vec2 TexCoord2;
layout(location = 3) in vec4 WorldPos;
layout(location = 4) in vec4 SplatId;
layout(location = 5) in vec3 Normal;
layout(location = 6) flat in int instanceID;
layout(location = 7) in vec2 TexCoord3;
layout(location = 8) in vec4 Color2;
layout(location = 9) in vec4 TexCoord34;
layout (location = 0) out vec4 FragColor;
layout (location = 1) out uint ObjectIndexOutputBuffer;
#endif

struct MaterialData
{
    float alphaTest;
    int layer_mask;
    int shader_id;
    int unlit;
    int brightAtNight;
    int interior;
    int translucent;
    int texture1Index;
    int texture2Index;
    int texture3Index;
    int vertex_shader;
    int one_layer;
    int texture4Index;
    int height1Index;
    int height2Index;
    int height3Index;
    int height4Index;
    int reflectionIndex;
    int more_uv; // where the third and the fourth coordinates of the group are in moreCoordinates, -1 = it has none
    int wmo_pad;
};
layout(std430, set = 1, binding = 0) readonly buffer MaterialDataArray { MaterialData materials[]; };
#define M(field) materials[MATERIAL_INDEX].field

int orInt(int a, int b)
{
    return min(1, a + b);
}

vec3 min3(vec3 a, vec3 b)
{
    return vec3(min(a.x, b.x), min(a.y, b.y), min(a.z, b.z));
}

vec3 max3(vec3 a, vec3 b)
{
    return vec3(max(a.x, b.x), max(a.y, b.y), max(a.z, b.z));
}

#ifdef DEPTH_PASS

void main()
{
    // depth/shadow pass: cutout discard only, no color output (must match the forward cutout)
    if (SAMPLE_BINDLESS(M(texture1Index), TexCoord.xy).a < M(alphaTest))
        discard;
    float makeTranslucent = mix(float(1), float(int((gl_FragCoord.x + gl_FragCoord.y)) % 2), float(M(translucent)));
    if (makeTranslucent < 0.5)
        discard;
}

#else

void main()
{
    PIXEL_SETUP_INSTANCING(instanceID);

    vec4 tex = SAMPLE_BINDLESS(M(texture1Index), TexCoord.xy);

    if (tex.a < M(alphaTest))
        discard;

    float makeTranslucent = mix(float(1), float(int((gl_FragCoord.x + gl_FragCoord.y)) % 2), float(M(translucent)));
    if (makeTranslucent < 0.5)
        discard;

    // the names are those of WmoPixelShader
    int shader = M(shader_id);
    vec4 tex2 = shader >= 3 && shader != 4 ? SAMPLE_BINDLESS(M(texture2Index), TexCoord2.xy) : vec4(0.0);
    vec4 tex3 = shader == 7 || shader == 10 || shader == 11 || shader == 14 || shader == 15 || shader == 17 ? SAMPLE_BINDLESS(M(texture3Index), TexCoord3.xy) : vec4(0.0);
    // where nothing says how the layers are laid, only the first one is seen
    float blend = M(one_layer) != 0 ? 1.0 : Color2.a;
    vec3 diffuse = tex.rgb;
    // what shines on its own
    vec3 glow = vec3(0.0);

    if (shader == 3) // Env
        glow = tex2.rgb * tex.a;
    else if (shader == 5) // EnvMetal
        glow = tex.rgb * tex.a * tex2.rgb;
    else if (shader == 6) // TwoLayerDiffuse
        diffuse = mix(mix(tex.rgb, tex2.rgb, tex2.a), tex.rgb, blend);
    else if (shader == 7) // TwoLayerEnvMetal
    {
        vec4 layers = mix(tex, tex2, 1.0 - blend);
        diffuse = layers.rgb;
        glow = layers.rgb * layers.a * tex3.rgb;
    }
    else if (shader == 8) // TwoLayerTerrain
        diffuse = mix(tex2.rgb, tex.rgb, blend);
    else if (shader == 9) // DiffuseEmissive
        glow = tex2.rgb * tex2.a * blend;
    else if (shader == 10) // MaskedEnvMetal
        diffuse = mix(mix(tex.rgb * tex2.rgb * 2.0, tex3.rgb, clamp(tex3.a * blend, 0.0, 1.0)), tex.rgb, tex.a);
    else if (shader == 11) // EnvMetalEmissive
        glow = tex.rgb * tex.a * tex2.rgb + tex3.rgb * tex3.a * blend;
    else if (shader == 12) // TwoLayerDiffuseOpaque
        diffuse = mix(tex2.rgb, tex.rgb, blend);
    else if (shader == 13) // TwoLayerDiffuseEmissive
    {
        diffuse = mix(tex2.rgb * (1.0 - tex2.a), tex.rgb, blend);
        glow = tex2.rgb * tex2.a * (1.0 - blend);
    }
    else if (shader == 14) // AdditiveMaskedEnvMetal
        diffuse = mix(tex.rgb * tex2.rgb * 2.0 + tex3.rgb * clamp(tex3.a * blend, 0.0, 1.0), tex.rgb, tex.a);
    else if (shader == 15) // TwoLayerDiffuseMod2x
        diffuse = mix(mix(tex.rgb, tex2.rgb, tex2.a), tex.rgb, blend) * tex3.rgb * 2.0;
    else if (shader == 16) // TwoLayerDiffuseMod2xNA
        diffuse = mix(tex.rgb, tex.rgb * tex2.rgb * 2.0, blend);
    else if (shader == 17) // TwoLayerDiffuseAlpha
        diffuse = mix(mix(tex.rgb, tex2.rgb, tex2.a), tex.rgb, tex3.a) * tex3.rgb * 2.0;
    else if (shader == 18) // Layers
    {
        // Four layers, each with coordinates of its own, as much of each as the vertices say: the first three in the
        // color, the fourth has the rest. The alpha is how dark it is in the corners.
        vec4 weights = vec4(Color2.rgb, 1.0 - clamp(Color2.r + Color2.g + Color2.b, 0.0, 1.0));
        int mask = M(layer_mask);
        weights *= vec4(float(mask & 1), float((mask >> 1) & 1), float((mask >> 2) & 1), float((mask >> 3) & 1));
        // the layer which is higher at a place shows there: the edges follow the stones instead of fading over them
        vec4 heights = vec4(
            SAMPLE_BINDLESS(M(height1Index), TexCoord.xy).a, SAMPLE_BINDLESS(M(height2Index), TexCoord2.xy).a,
            SAMPLE_BINDLESS(M(height3Index), TexCoord34.xy).a, SAMPLE_BINDLESS(M(height4Index), TexCoord34.zw).a);
        weights *= max(heights, vec4(0.004));
        float highest = max(max(weights.x, weights.y), max(weights.z, weights.w));
        weights *= 1.0 - clamp(vec4(highest) - weights, 0.0, 1.0);
        float all = weights.x + weights.y + weights.z + weights.w;
        // nothing of the layers it has: the first one then
        weights = all > 0.00001 ? weights / all : vec4(1.0, 0.0, 0.0, 0.0);
        vec4 mixed = tex * weights.x + tex2 * weights.y + SAMPLE_BINDLESS(M(texture3Index), TexCoord34.xy) * weights.z +
            SAMPLE_BINDLESS(M(texture4Index), TexCoord34.zw) * weights.w;
        diffuse = mixed.rgb * (1.0 - Color2.a);
        glow = mixed.rgb * mixed.a * SAMPLE_BINDLESS(M(reflectionIndex), TexCoord3.xy).rgb;
    }

    uint decalPickId;
    vec3 decalGlow;
    diffuse = ApplyDecals(diffuse, Normal.xyz, WorldPos.xyz, false, decalGlow, decalPickId);

    vec3 lighted = lighting(diffuse, Normal.xyz, WorldPos.xyz);
    vec3 interiorLight = diffuse * max3(Color.rgb, vec3(0.3));
    vec3 finalColor = mix(lighted, interiorLight, float(M(interior)));
    finalColor = mix(finalColor, diffuse, float(orInt(M(brightAtNight), M(unlit))));

    FragColor = ApplyFog(vec4(finalColor + glow + decalGlow, 1.0), WorldPos.xyz);
    ObjectIndexOutputBuffer = decalPickId != 0u ? decalPickId : objectIndex;
}

#endif
