#version 450
#include "../internalShaders/theengine.cginc"

// x: how alpha is folded into colour for blend modes that ignore source alpha
// (1 = additive without alpha, 2 = modulate, 3 = modulate 2x, 4 = added over what its alpha left of the
// background: the colour counts as much as the alpha of the texture and of the particle say, or the fill
// around the picture in the texture would show as a square)
layout(std430, set = 1, binding = 2) readonly buffer EffectParams { vec4 effectParams; };

layout(location = 0) in vec4 vColor;
layout(location = 1) in vec2 vUV;
layout(location = 2) flat in int vTexture;
layout(location = 3) flat in float vAlphaTest;
layout(location = 4) flat in ivec2 vMoreTextures;
layout(location = 5) in vec4 vMoreUV;
layout(location = 6) flat in int vLayers; // 0 = two colours and three alphas multiplied, 1 = three of both, 2 = channels
layout(location = 0) out vec4 FragColor;

void main()
{
    vec4 color = SAMPLE_BINDLESS(vTexture, vUV);
    vec4 second = vec4(1.0);
    vec4 third = vec4(1.0);
    if (vMoreTextures.x >= 0)
        second = SAMPLE_BINDLESS(vMoreTextures.x, vMoreUV.xy);
    if (vMoreTextures.y >= 0)
        third = SAMPLE_BINDLESS(vMoreTextures.y, vMoreUV.zw);
    if (vLayers == 2)
        color = vec4(1.0, 1.0, 1.0, color.r * second.g * third.b);
    else
        color *= second * (vLayers == 1 ? third : vec4(1.0, 1.0, 1.0, third.a));
    color *= vColor;
    if (color.a < vAlphaTest)
        discard;
    if (effectParams.x == 1.0)
        color.rgb *= vLayers == 2 ? color.a : vColor.a;
    else if (effectParams.x == 2.0)
        color.rgb = mix(vec3(1.0), color.rgb, color.a);
    else if (effectParams.x == 4.0)
        color.rgb *= color.a;
    else if (effectParams.x == 3.0)
        color.rgb = mix(vec3(0.5), color.rgb, color.a);
    FragColor = clamp(color, 0.0, 1.0);
}
