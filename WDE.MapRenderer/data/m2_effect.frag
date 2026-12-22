#version 450
#include "../internalShaders/theengine.cginc"

// x: how alpha is folded into colour for blend modes that ignore source alpha
// (1 = additive without alpha, 2 = modulate, 3 = modulate 2x)
layout(std430, set = 1, binding = 2) readonly buffer EffectParams { vec4 effectParams; };

layout(location = 0) in vec4 vColor;
layout(location = 1) in vec2 vUV;
layout(location = 2) flat in int vTexture;
layout(location = 3) flat in float vAlphaTest;
layout(location = 0) out vec4 FragColor;

void main()
{
    vec4 color = SAMPLE_BINDLESS(vTexture, vUV) * vColor;
    if (color.a < vAlphaTest)
        discard;
    if (effectParams.x == 1.0)
        color.rgb *= vColor.a;
    else if (effectParams.x == 2.0)
        color.rgb = mix(vec3(1.0), color.rgb, color.a);
    else if (effectParams.x == 3.0)
        color.rgb = mix(vec3(0.5), color.rgb, color.a);
    FragColor = clamp(color, 0.0, 1.0);
}
