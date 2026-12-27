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

    else if (shader == 18 || shader == 19) // Layers, LayersRest
    {
        // Four layers, each with coordinates of its own, as much of each as the vertices say. They are drawn in
        // two goes, two layers a go: a vertex has two sets of coordinates.
        vec3 first = Color2.rgb;
        vec4 weights = vec4(first, 1.0 - clamp(first.r + first.g + first.b, 0.0, 1.0));
        int mask = M(layer_mask);
        weights *= vec4(float(mask & 1), float((mask >> 1) & 1), float((mask >> 2) & 1), float((mask >> 3) & 1));
        float all = weights.x + weights.y + weights.z + weights.w;
        // nothing of the layers it has: the first one then
        weights = all > 0.0001 ? weights / all : vec4(1.0, 0.0, 0.0, 0.0);
        vec2 mine = shader == 18 ? weights.xy : weights.zw;
        diffuse = tex.rgb * mine.x + SAMPLE_BINDLESS(M(texture2Index), TexCoord2.xy).rgb * mine.y;
    }

    uint decalPickId = 0u;
    vec3 decalGlow = vec3(0.0);
    if (shader != 19)
        diffuse = ApplyDecals(diffuse, Normal.xyz, WorldPos.xyz, false, decalGlow, decalPickId);

    vec3 lighted = lighting(diffuse, Normal.xyz, WorldPos.xyz);
    vec3 interiorLight = diffuse * max3(Color.rgb, vec3(0.3));
    vec3 finalColor = mix(lighted, interiorLight, float(M(interior)));
    finalColor = mix(finalColor, diffuse, float(orInt(M(brightAtNight), M(unlit))));

    FragColor = ApplyFog(vec4(finalColor + glow + decalGlow, 1.0), WorldPos.xyz);
    if (shader == 19)
    {
        // added to what the first go drew: only what these layers bring, not the light and the fog once more
        vec3 nothing = mix(lighting(vec3(0.0), Normal.xyz, WorldPos.xyz), vec3(0.0), float(max(M(interior), orInt(M(brightAtNight), M(unlit)))));
        FragColor = vec4(max(FragColor.rgb - ApplyFog(vec4(nothing, 1.0), WorldPos.xyz).rgb, vec3(0.0)), 1.0);
    }
    ObjectIndexOutputBuffer = decalPickId != 0u ? decalPickId : objectIndex;
}

#endif
