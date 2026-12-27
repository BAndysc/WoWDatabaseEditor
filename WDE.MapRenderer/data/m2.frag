#version 450
#include "../internalShaders/theengine.cginc"

layout(location = 1) in vec2 TexCoord;
layout(location = 2) in vec2 TexCoord2;
layout(location = 6) in vec4 VertexColor;
layout(location = 8) in vec2 TexCoord3;
layout(location = 9) flat in vec4 TextureWeights;
#ifndef DEPTH_PASS
layout(location = 0) in vec4 Color;
layout(location = 3) in vec4 WorldPos;
layout(location = 4) in vec4 SplatId;
layout(location = 5) in vec3 Normal;
layout(location = 7) flat in int instanceID;
layout (location = 0) out vec4 FragColor;
layout (location = 1) out uint ObjectIndexOutputBuffer;
#endif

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
#define M(field) materials[MATERIAL_INDEX].field

#define FLAG_SOLID 1
#define FLAG_SKY 2
#define FLAG_PREMULTIPLIED 4

// color which the fog adds, bits 8+ of the flags
#define FOG_BLACK 1
#define FOG_WHITE 2
#define FOG_GRAY 3
#define FOG_NONE 4
#define FOG_PREMULTIPLIED 5

// specular = glow which is added after the lighting
vec4 ShadeCModel(int pixelId, vec4 tex1, vec4 tex2, vec4 tex3, vec4 tex4, vec4 weights, out vec3 specular)
{
    vec4 result = vec4(0.0, 0.0, 0.0, 1.0);
    vec4 diffuseColor = vec4(1.0, 1.0, 1.0, 1.0);
    vec4 pixelColor1 = vec4(1.0, 1.0, 1.0, 1.0);
    specular = vec3(0.0, 0.0, 0.0);

    // based on Deamon's code, thank you!
    // https://github.com/Deamon87/WebWowViewerCpp/blob/master/wowViewerLib/shaders/glsl/vulkan/m2Shader.frag
    if (pixelId == 0) { //Combiners_Opaque
        result.rgb = diffuseColor.rgb * tex1.rgb;
    } else if (pixelId == 1) { //Combiners_Mod
        result.rgb = diffuseColor.rgb * tex1.rgb;
        result.a = tex1.a;
    } else if (pixelId == 2) { //Combiners_Opaque_Mod
        result.rgb = diffuseColor.rgb * tex1.rgb * tex2.rgb;
        result.a = tex2.a;
    } else if (pixelId == 3) { //Combiners_Opaque_Mod2x
        result.rgb = diffuseColor.rgb * tex1.rgb * tex2.rgb * 2.0;
        result.a = tex2.a * 2.0;
    } else if (pixelId == 4) { //Combiners_Opaque_Mod2xNA
        result.rgb = diffuseColor.rgb * tex1.rgb * tex2.rgb * 2.0;
    } else if (pixelId == 5) { //Combiners_Opaque_Opaque
        result.rgb = diffuseColor.rgb * tex1.rgb * tex2.rgb;
    }
    else if (pixelId == 6) { //Combiners_Mod_Mod
        result.rgb = diffuseColor.rgb * tex1.rgb * tex2.rgb;
        result.a = tex1.a * tex2.a;
    } else if (pixelId == 7) { //Combiners_Mod_Mod2x
        result.rgb = diffuseColor.rgb * tex1.rgb * tex2.rgb * 2.0;
        result.a = tex1.a * tex2.a * 2.0;
    } else if (pixelId == 8) { //Combiners_Mod_Add
        result.rgb = diffuseColor.rgb * tex1.rgb;
        result.a = tex1.a + tex2.a;
        specular = tex2.rgb;
    } else if (pixelId == 9) { //Combiners_Mod_Mod2xNA
        result.rgb = diffuseColor.rgb * tex1.rgb * tex2.rgb * 2.0;
        result.a = tex1.a;
    } else if (pixelId == 10) { //Combiners_Mod_AddNA
        result.rgb = diffuseColor.rgb * tex1.rgb;
        result.a = tex1.a;
        specular = tex2.rgb;
    } else if (pixelId == 11) { //Combiners_Mod_Opaque
        result.rgb = diffuseColor.rgb * tex1.rgb * tex2.rgb;
        result.a = tex1.a;
    } else if (pixelId == 12) { //Combiners_Opaque_Mod2xNA_Alpha
        result.rgb = diffuseColor.rgb * mix(tex1.rgb * tex2.rgb * 2.0, tex1.rgb, vec3(tex1.a));
    } else if (pixelId == 13) { //Combiners_Opaque_AddAlpha
        result.rgb = diffuseColor.rgb * tex1.rgb;
        specular = tex2.rgb * tex2.a;
    } else if (pixelId == 14) { //Combiners_Opaque_AddAlpha_Alpha
        result.rgb = diffuseColor.rgb * tex1.rgb;
        specular = tex2.rgb * tex2.a * (1.0 - tex1.a);
    } else if (pixelId == 15) { //Combiners_Opaque_Mod2xNA_Alpha_Add
        result.rgb = diffuseColor.rgb * mix(tex1.rgb * tex2.rgb * 2.0, tex1.rgb, vec3(tex1.a));
        specular = tex3.rgb * tex3.a * weights.z;
    } else if (pixelId == 16) { //Combiners_Mod_AddAlpha
        result.rgb = diffuseColor.rgb * tex1.rgb;
        result.a = tex1.a;
        specular = tex2.rgb * tex2.a;
    } else if (pixelId == 17) { //Combiners_Mod_AddAlpha_Alpha
        result.rgb = diffuseColor.rgb * tex1.rgb;
        result.a = tex1.a + tex2.a * (0.3 * tex2.r + 0.59 * tex2.g + 0.11 * tex2.b);
        specular = tex2.rgb * tex2.a * (1.0 - tex1.a);
    } else if (pixelId == 18) { //Combiners_Opaque_Alpha_Alpha
        result.rgb = diffuseColor.rgb * mix(mix(tex1.rgb, tex2.rgb, vec3(tex2.a)), tex1.rgb, vec3(tex1.a));
    } else if (pixelId == 19) { //Combiners_Opaque_Mod2xNA_Alpha_3s
        result.rgb = diffuseColor.rgb * mix(tex1.rgb * tex2.rgb * 2.0, tex3.rgb, vec3(tex3.a));
    } else if (pixelId == 20) { //Combiners_Opaque_AddAlpha_Wgt
        result.rgb = diffuseColor.rgb * tex1.rgb;
        specular = tex2.rgb * tex2.a * weights.y;
    } else if (pixelId == 21) { //Combiners_Mod_Add_Alpha
        result.rgb = diffuseColor.rgb * tex1.rgb;
        result.a = tex1.a + tex2.a;
        specular = tex2.rgb * (1.0 - tex1.a);
    } else if (pixelId == 22) { //Combiners_Opaque_ModNA_Alpha
        result.rgb = diffuseColor.rgb * mix(tex1.rgb * tex2.rgb, tex1.rgb, vec3(tex1.a));
    }
    else if (pixelId == 23) { //Combiners_Mod_AddAlpha_Wgt
        result.rgb = diffuseColor.rgb * tex1.rgb;
        result.a = tex1.a;
        specular = tex2.rgb * tex2.a * weights.y;
    } else if (pixelId == 24) { //Combiners_Opaque_Mod_Add_Wgt
        result.rgb = diffuseColor.rgb * mix(tex1.rgb, tex2.rgb, tex2.a);
        specular = tex1.rgb * tex1.a * weights.x;
    } else if (pixelId == 25) { //Combiners_Opaque_Mod2xNA_Alpha_UnshAlpha
        float glow = clamp(tex3.a * weights.z, 0.0, 1.0);
        result.rgb = diffuseColor.rgb * mix(tex1.rgb * tex2.rgb * 2.0, tex1.rgb, tex1.a) * (1.0 - glow);
        specular = tex3.rgb * glow;
    } else if (pixelId == 26) { //Combiners_Mod_Dual_Crossfade
        result = mix(mix(tex1, tex2, clamp(weights.y, 0.0, 1.0)), tex3, clamp(weights.z, 0.0, 1.0));
    } else if (pixelId == 27) { //Combiners_Opaque_Mod2xNA_Alpha_Alpha
        result.rgb = diffuseColor.rgb * mix(mix(tex1.rgb * tex2.rgb * 2.0, tex3.rgb, tex3.a), tex1.rgb, tex1.a);
    } else if (pixelId == 28) { //Combiners_Mod_Masked_Dual_Crossfade
        result = mix(mix(tex1, tex2, clamp(weights.y, 0.0, 1.0)), tex3, clamp(weights.z, 0.0, 1.0));
        result.a *= tex4.a;
    } else if (pixelId == 29) { //Combiners_Opaque_Alpha
        result.rgb = diffuseColor.rgb * mix(tex1.rgb, tex2.rgb, tex2.a);
    }
    else if (pixelId == 30 || pixelId == 32) //Guild, Guild_Opaque: a tabard, the colors of the guild are not known
    {
        result.rgb = diffuseColor.rgb * mix(tex1.rgb * mix(vec3(1.0), tex2.rgb, tex2.a), tex3.rgb, tex3.a);
        result.a = pixelId == 30 ? tex1.a : 1.0;
    }
    else if (pixelId == 31) //Guild_NoBorder
    {
        result.rgb = diffuseColor.rgb * tex1.rgb * mix(vec3(1.0), tex2.rgb, tex2.a);
        result.a = tex1.a;
    }
    else if (pixelId == 34) //Illum
    {
        result.rgb = diffuseColor.rgb * tex1.rgb;
        result.a = tex1.a;
    }
    else if (pixelId == 35) //Combiners_Mod_Mod_Mod_Const
    {
        result.rgb = diffuseColor.rgb * tex1.rgb * tex2.rgb * tex3.rgb;
        result.a = tex1.a * tex2.a * tex3.a;
    }
    else if (pixelId == 36) //Combiners_Mod_Mod_Depth
    {
        result.rgb = diffuseColor.rgb * tex1.rgb * tex2.rgb;
        result.a = tex1.a * tex2.a;
    }
    else if (pixelId == 33) //Combiners_Mod_Depth
    {
        result.rgb = diffuseColor.rgb * 2.0 * tex1.rgb;
        result.a = tex1.a;
    }
    else if (pixelId == 50)
    {
        result.rgb = diffuseColor.rgb * tex1.rgb;
        result.a = diffuseColor.a;
    }
    else if (pixelId == 51) // CModelPixelShaderID::Opaque_Opaque
    {
        result.rgb = diffuseColor.rgb * tex1.rgb * tex2.rgb;
        result.a = diffuseColor.a;
    }
    else if (pixelId == 52) // CModelPixelShaderID::Opaque_Mod
    {
        result.rgb = diffuseColor.rgb * tex1.rgb * tex2.rgb;
        result.a = tex2.a * diffuseColor.a;
    }
    else if (pixelId == 53) // CModelPixelShaderID::Opaque_Mod2x
    {
        result.rgb = diffuseColor.rgb * 2.0 * tex1.rgb * tex2.rgb;
        result.a = diffuseColor.a * 2.0 * tex2.a;
    }
    else if (pixelId == 54) // CModelPixelShaderID::Opaque_Mod2xNA
    {
        result.rgb = diffuseColor.rgb * 2.0 * tex1.rgb * tex2.rgb;
        result.a = diffuseColor.a;
    }
    else if (pixelId == 55) // CModelPixelShaderID::Opaque_Add)
    {
        result.rgb = diffuseColor.rgb * tex1.rgb + tex2.rgb;
        result.a = diffuseColor.a + tex1.a;
    }
    else if (pixelId == 56) // CModelPixelShaderID::Opaque_AddNA)
    {
        result.rgb = diffuseColor.rgb * tex1.rgb + tex2.rgb;
        result.a = diffuseColor.a;
    }
    else if (pixelId == 57) //CModelPixelShaderID::Opaque_AddAlpha)
    {
        result.rgb = diffuseColor.rgb * tex1.rgb;
        result.a = diffuseColor.a;
        specular = tex2.rgb * tex2.a;
    }
    else if (pixelId == 58) //CModelPixelShaderID::Opaque_AddAlpha_Alpha)
    {
        result.rgb = diffuseColor.rgb * tex1.rgb;
        result.a = diffuseColor.a;
        specular = tex2.rgb * tex2.a * (1.0 - tex1.a);
    }
    else if (pixelId == 59) //CModelPixelShaderID::Opaque_Mod2xNA_Alpha)
    {
        result.rgb = diffuseColor.rgb * mix(tex1.rgb * tex2.rgb * 2.0, tex1.rgb, tex1.aaa);
        result.a = diffuseColor.a;
    }
    else if (pixelId == 60) //CModelPixelShaderID::Mod)
    {
        result.rgb = diffuseColor.rgb * tex1.rgb;
        result.a = diffuseColor.a * tex1.a;
    }
    else if (pixelId == 61) //CModelPixelShaderID::Mod_Opaque)
    {
        result.rgb = diffuseColor.rgb * tex1.rgb * tex2.rgb;
        result.a = diffuseColor.a * tex1.a;
    }
    else if (pixelId == 62) //CModelPixelShaderID::Mod_Mod)
    {
        result.rgb = diffuseColor.rgb * tex1.rgb * tex2.rgb;
        result.a = diffuseColor.a * tex1.a * tex2.a;
    }
    else if (pixelId == 63) //CModelPixelShaderID::Mod_Mod2x)
    {
        result.rgb = diffuseColor.rgb * 2.0 * tex1.rgb * tex2.rgb;
        result.a = diffuseColor.a * 2.0 * tex1.a * tex2.a;
    }
    else if (pixelId == 64) //CModelPixelShaderID::Mod_Mod2xNA)
    {
        result.rgb = diffuseColor.rgb * 2.0 * tex1.rgb * tex2.rgb;
        result.a = tex1.a * diffuseColor.a;
    }
    else if (pixelId == 65) //CModelPixelShaderID::Mod_Add)
    {
        result.rgb = diffuseColor.rgb * tex1.rgb;
        result.a = diffuseColor.a * (tex1.a + tex2.a);
        specular = tex2.rgb;
    }
    else if (pixelId == 66) //CModelPixelShaderID::Mod_AddNA)
    {
        result.rgb = diffuseColor.rgb * tex1.rgb;
        result.a = tex1.a * diffuseColor.a;
        specular = tex2.rgb;
    }
    else if (pixelId == 67) //CModelPixelShaderID::Mod2x)
    {
        result.rgb = diffuseColor.rgb * 2.0 * tex1.rgb;
        result.a = diffuseColor.a * 2.0 * tex1.a;
    }
    else if (pixelId == 68) //CModelPixelShaderID::Mod2x_Mod)
    {
        result.rgb = diffuseColor.rgb * 2.0 * tex1.rgb * tex2.rgb;
        result.a = diffuseColor.a * 2.0 * tex1.a * tex2.a;
    }
    else if (pixelId == 69) //CModelPixelShaderID::Mod2x_Mod2x)
    {
        result = diffuseColor * 4.0 * tex1 * tex2;
    }
    else if (pixelId == 70) //CModelPixelShaderID::Add)
    {
        result = diffuseColor + tex1;
    }
    else if (pixelId == 71) //CModelPixelShaderID::Add_Mod)
    {
        result.rgb = (diffuseColor.rgb + tex1.rgb) * tex2.a;
        result.a = (diffuseColor.a + tex1.a) * tex2.a;
    }
    else if (pixelId == 72) //CModelPixelShaderID::Fade)
    {
        result.rgb = (tex1.rgb - diffuseColor.rgb) * diffuseColor.a + diffuseColor.rgb;
        result.a = diffuseColor.a;
    }
    else if (pixelId == 73) //CModelPixelShaderID::Decal)
    {
        result.rgb = (diffuseColor.rgb - tex1.rgb) * diffuseColor.a + tex1.rgb;
        result.a = diffuseColor.a;
    }

    return result;
}

#define IS_CROSSFADE(pixelId) ((pixelId) == 26 || (pixelId) == 28)

vec4 ShadeSurface(out vec3 specular)
{
    int pixelId = M(pixel_shader);
    bool crossfade = IS_CROSSFADE(pixelId); // variants of one picture; the 4th texture masks them
    vec4 tex1 = SAMPLE_BINDLESS(M(texture1Index), TexCoord.xy);
    vec4 tex2 = SAMPLE_BINDLESS(M(texture2Index), crossfade ? TexCoord : TexCoord2);
    vec4 tex3 = SAMPLE_BINDLESS(M(texture3Index), crossfade ? TexCoord : TexCoord3);
    vec4 tex4 = SAMPLE_BINDLESS(M(texture4Index), TexCoord2);
    vec4 result = ShadeCModel(pixelId, tex1, tex2, tex3, tex4, TextureWeights, specular);

    if (result.a < M(alphaTest))
        discard;

    // what is not blended fades by losing more and more of its pixels
    if (VertexColor.a < 0.996 && (M(flags) & (FLAG_SOLID | FLAG_SKY)) == FLAG_SOLID &&
        VertexColor.a <= fract(52.9829189 * fract(dot(floor(gl_FragCoord.xy), vec2(0.06711056, 0.00583715)))))
        discard;

    float makeTranslucent = mix(float(1), float(int((gl_FragCoord.x + gl_FragCoord.y)) % 2), float(M(translucent)));
    if (makeTranslucent < 0.5)
        discard;

    return result * VertexColor;
}

#ifdef DEPTH_PASS

void main()
{
    // depth/shadow pass: run the same combiner the forward pass uses so the cutout alpha matches
    // exactly, then discard; no color/lighting/decals/output.
    vec3 specular;
    ShadeSurface(specular);
}

#else

vec4 ApplySurfaceFog(vec4 color, int fogMode)
{
    if (fogMode == FOG_NONE)
        return color;
    vec4 fogged = ApplyFog(color, WorldPos.xyz);
    if (fogMode == 0)
        return vec4(fogged.rgb, color.a);

    float fogFactor = FogAmount(WorldPos.xyz);
    vec3 target = fogMode == FOG_WHITE ? vec3(1.0) :
        fogMode == FOG_GRAY ? vec3(0.5) :
        fogMode == FOG_PREMULTIPLIED ? FogColorAt(WorldPos.xyz) * color.a : vec3(0.0);
    return vec4(mix(color.rgb, target, fogFactor), color.a);
}

void main()
{
    PIXEL_SETUP_INSTANCING(instanceID);

    vec3 specular;
    vec4 col = ShadeSurface(specular);
    int flags = M(flags);
    if ((flags & FLAG_PREMULTIPLIED) != 0)
    {
        col.rgb *= VertexColor.a;
        specular *= VertexColor.a;
    }

    if ((flags & FLAG_SKY) != 0)
    {
        FragColor = clamp(vec4(col.rgb + specular, col.a), 0.0, 1.0);
        ObjectIndexOutputBuffer = 0u;
        return;
    }

    uint decalPickId;
    vec3 decalGlow;
    col.rgb = ApplyDecals(col.rgb, Normal.xyz, WorldPos.xyz, true, decalGlow, decalPickId);

    vec3 lighted = lighting(col.rgb, Normal.xyz, WorldPos.xyz);
    FragColor = vec4(mix(lighted, col.rgb, float(M(unlit))) + decalGlow + specular, col.a);

    vec4 highlighted = FragColor + vec4(0.1, 0.1, 0.1, 0.0);
    FragColor = mix(FragColor, highlighted, M(highlight));

    FragColor = vec4(mix(FragColor.rgb, vec3(1.0, 0.0, 0.0), M(notSupported)), col.a);
    ObjectIndexOutputBuffer = decalPickId != 0u ? decalPickId : objectIndex;
    int fogMode = flags >> 8;
    FragColor = ApplySurfaceFog(FragColor, fogMode);
    // the blending expects it, also when the target is HDR
    FragColor.a = clamp(FragColor.a, 0.0, 1.0);
    if (fogMode == FOG_WHITE || fogMode == FOG_GRAY)
        FragColor.rgb = clamp(FragColor.rgb, 0.0, 1.0);
}

#endif
