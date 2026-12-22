#version 450
#include "theengine.cginc"

// Bloom and tone mapping of the HDR scene. The bright parts of the scene go to a half resolution image, which is
// shrunk a few times, then the small images are added back to the bigger ones; the sum is the glow.

layout(location = 0) out vec4 FragColor;

layout(std140, set = 1, binding = 0) uniform MaterialData
{
    int pass;
    int sourceIndex;
    int bloomIndex;
    float threshold;
    vec2 uvScale;     // the part of the source which is in use
    vec2 sourceTexel; // in uv
    vec2 targetSize;  // in pixels
    float softness;
    float intensity;
    float exposure;
    float compressionStart; // 1 or more = cut instead of compressing
    float desaturation;
    int padding0;
};

#define PASS_BRIGHT 0
#define PASS_SHRINK 1
#define PASS_GROW 2
#define PASS_RESOLVE 3

vec3 source(vec2 uv)
{
    return SAMPLE_BINDLESS(sourceIndex, clamp(uv, sourceTexel * 0.5, uvScale - sourceTexel * 0.5)).rgb;
}

float peak(vec3 color)
{
    return max(color.r, max(color.g, color.b));
}

vec3 brightPart(vec3 color)
{
    // broken pixels would spread over the whole glow
    if (any(isnan(color)) || any(isinf(color)))
        return vec3(0.0);
    color = clamp(color * exposure, 0.0, 16.0);
    float brightness = peak(color);
    float knee = threshold * softness + 1e-4;
    float soft = clamp(brightness - threshold + knee, 0.0, 2.0 * knee);
    float contribution = max(soft * soft / (4.0 * knee), brightness - threshold);
    return color * contribution / max(brightness, 1e-4);
}

// four pixels; a single very bright one doesn't dominate, else it would flicker when the camera moves
vec4 weighted(vec2 uv, float weight)
{
    vec3 color = brightPart(source(uv));
    weight /= 1.0 + peak(color);
    return vec4(color * weight, weight);
}

vec3 bright(vec2 uv)
{
    vec4 sum = weighted(uv, 4.0)
        + weighted(uv + sourceTexel * vec2(-1.0, -1.0), 1.0) + weighted(uv + sourceTexel * vec2(1.0, -1.0), 1.0)
        + weighted(uv + sourceTexel * vec2(-1.0, 1.0), 1.0) + weighted(uv + sourceTexel * vec2(1.0, 1.0), 1.0);
    return sum.rgb / sum.a;
}

vec3 shrink(vec2 uv)
{
    vec2 t = sourceTexel;
    vec3 inner = source(uv + t * vec2(-1, -1)) + source(uv + t * vec2(1, -1)) + source(uv + t * vec2(-1, 1)) + source(uv + t * vec2(1, 1));
    vec3 corners = source(uv + t * vec2(-2, -2)) + source(uv + t * vec2(2, -2)) + source(uv + t * vec2(-2, 2)) + source(uv + t * vec2(2, 2));
    vec3 sides = source(uv + t * vec2(0, -2)) + source(uv + t * vec2(-2, 0)) + source(uv + t * vec2(2, 0)) + source(uv + t * vec2(0, 2));
    return inner * 0.125 + corners * 0.03125 + sides * 0.0625 + source(uv) * 0.125;
}

vec3 grow(vec2 uv)
{
    vec2 t = sourceTexel;
    vec3 corners = source(uv + t * vec2(-1, -1)) + source(uv + t * vec2(1, -1)) + source(uv + t * vec2(-1, 1)) + source(uv + t * vec2(1, 1));
    vec3 sides = source(uv + t * vec2(0, -1)) + source(uv + t * vec2(-1, 0)) + source(uv + t * vec2(1, 0)) + source(uv + t * vec2(0, 1));
    return (corners + sides * 2.0 + source(uv) * 4.0) / 16.0;
}

vec3 compress(vec3 color)
{
    float before = peak(color);
    if (compressionStart >= 1.0 || before <= compressionStart)
        return color;
    float range = 1.0 - compressionStart;
    float after = 1.0 - range * range / (before - compressionStart + range);
    float white = 1.0 - 1.0 / (desaturation * (before - after) + 1.0);
    return mix(color * after / before, vec3(after), white);
}

void main()
{
    vec2 uv = gl_FragCoord.xy / targetSize * uvScale;
    if (pass == PASS_BRIGHT)
        FragColor = vec4(bright(uv), 1.0);
    else if (pass == PASS_SHRINK)
        FragColor = vec4(shrink(uv), 1.0);
    else if (pass == PASS_GROW)
        FragColor = vec4(grow(uv) * intensity, 1.0);
    else
    {
        vec4 scene = SAMPLE_BINDLESS(sourceIndex, clamp(uv, sourceTexel * 0.5, uvScale - sourceTexel * 0.5));
        vec3 color = max(scene.rgb, vec3(0.0)) * exposure;
        if (intensity > 0.0)
            color += SAMPLE_BINDLESS(bloomIndex, gl_FragCoord.xy / targetSize).rgb * intensity;
        FragColor = vec4(compress(color), clamp(scene.a, 0.0, 1.0));
    }
}
