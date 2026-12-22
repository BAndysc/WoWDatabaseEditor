#version 450
#include "../internalShaders/theengine.cginc"

layout(location = 1) in vec2 TexCoord;
layout(location = 2) in vec3 WorldPos;
layout(location = 3) flat in uint TextureIndex;
#ifndef DEPTH_PASS
layout(location = 4) in vec3 Normal;
layout(location = 5) in vec2 CellCoord;
layout(location = 6) flat in int instanceID;
layout (location = 0) out vec4 FragColor;
layout (location = 1) out uint ObjectIndexOutputBuffer;
#endif

struct MaterialData
{
    float alphaTest;
    float fadeStart;
    float fadeEnd;
    float padding;
};
layout(std430, set = 1, binding = 0) readonly buffer MaterialDataArray { MaterialData materials[]; };
#define M(field) materials[MATERIAL_INDEX].field

vec4 Surface()
{
    vec4 tex = SAMPLE_BINDLESS(TextureIndex, TexCoord);
    // smaller mip levels are more transparent, thin blades would vanish in the distance
    float lod = max(0.0, textureQueryLod(sampler2D(bindlessTextures[BINDLESS_TEX_SLOT(TextureIndex)], bindlessSamplers[BINDLESS_SMP_SLOT(TextureIndex)]), TexCoord).x);
    if (tex.a * (1.0 + lod * 0.25) < M(alphaTest))
        discard;

    // fades by losing more and more of its pixels
    float visible = 1.0 - smoothstep(M(fadeStart), M(fadeEnd), distance(cameraPos.xyz, WorldPos));
    if (visible < 0.996 && visible <= fract(52.9829189 * fract(dot(floor(gl_FragCoord.xy), vec2(0.06711056, 0.00583715)))))
        discard;
    return tex;
}

#ifdef DEPTH_PASS

void main()
{
    Surface();
}

#else

void main()
{
    PIXEL_SETUP_INSTANCING(instanceID);

    vec3 color = Surface().rgb;

    // the baked shadows of the terrain, see lit.frag
    if (cascadeCount <= 0)
    {
        vec2 cell = vec2(float(drawDataY % 16), float(drawDataY / 16));
        vec2 within = (0.5 + clamp(CellCoord, 0.0, 1.0) * 63.0) / 64.0;
        float shadow = SAMPLE_BINDLESS(drawDataX, (cell + within) / 16.0).a * 49.0 / 81.0;
        color *= 1.0 - 0.5 * shadow * lightIntensity;
    }

    FragColor = ApplyFog(vec4(lighting(color, normalize(Normal), WorldPos), 1.0), WorldPos);
    ObjectIndexOutputBuffer = 0u;
}

#endif
