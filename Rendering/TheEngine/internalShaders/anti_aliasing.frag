#version 450
#extension GL_EXT_nonuniform_qualifier : require
// Fast approximate anti-aliasing: finds the edges by the brightness, walks along each one to its both ends
// and moves the sample across the edge by how far the pixel is from the closer end.
layout(set = 2, binding = 0) uniform texture2D bindlessTextures[16384];
layout(set = 2, binding = 1) uniform sampler bindlessSamplers[128];
#define SCENE(uv) textureLod(sampler2D(bindlessTextures[nonuniformEXT(uint(sceneIndex) & 0xFFFFFu)], bindlessSamplers[nonuniformEXT(uint(sceneIndex) >> 20u)]), uv, 0.0)

layout(location = 0) out vec4 FragColor;

layout(std140, set = 1, binding = 0) uniform MaterialData
{
    int sceneIndex;
    float edgeThreshold;
    float subpixel;
    int padding0;
};

const float DARK_THRESHOLD = 0.03; // no edges in the dark, nobody would see them
const int STEPS = 10;
const float STEP_SIZE[STEPS] = float[](1.0, 1.0, 1.0, 1.0, 1.5, 2.0, 2.0, 2.0, 4.0, 8.0);

float Luma(vec3 color)
{
    return dot(color, vec3(0.299, 0.587, 0.114));
}

float LumaAt(vec2 uv)
{
    return Luma(SCENE(uv).rgb);
}

void main()
{
    vec2 texel = 1.0 / vec2(textureSize(sampler2D(bindlessTextures[nonuniformEXT(uint(sceneIndex) & 0xFFFFFu)], bindlessSamplers[nonuniformEXT(uint(sceneIndex) >> 20u)]), 0));
    vec2 uv = gl_FragCoord.xy * texel;

    vec4 center = SCENE(uv);
    float m = Luma(center.rgb);
    float n = LumaAt(uv + vec2(0, -1) * texel);
    float s = LumaAt(uv + vec2(0, 1) * texel);
    float w = LumaAt(uv + vec2(-1, 0) * texel);
    float e = LumaAt(uv + vec2(1, 0) * texel);

    float highest = max(m, max(max(n, s), max(w, e)));
    float lowest = min(m, min(min(n, s), min(w, e)));
    float range = highest - lowest;
    if (range < max(DARK_THRESHOLD, highest * edgeThreshold))
    {
        FragColor = center;
        return;
    }

    float nw = LumaAt(uv + vec2(-1, -1) * texel);
    float ne = LumaAt(uv + vec2(1, -1) * texel);
    float sw = LumaAt(uv + vec2(-1, 1) * texel);
    float se = LumaAt(uv + vec2(1, 1) * texel);

    float horizontalEdge = abs(nw + sw - 2.0 * w) + 2.0 * abs(n + s - 2.0 * m) + abs(ne + se - 2.0 * e);
    float verticalEdge = abs(nw + ne - 2.0 * n) + 2.0 * abs(w + e - 2.0 * m) + abs(sw + se - 2.0 * s);
    bool horizontal = horizontalEdge >= verticalEdge;

    // which side of the pixel the edge is on
    float negative = horizontal ? n : w;
    float positive = horizontal ? s : e;
    float negativeGradient = abs(negative - m);
    float positiveGradient = abs(positive - m);
    bool onNegative = negativeGradient >= positiveGradient;
    vec2 across = (horizontal ? vec2(0, texel.y) : vec2(texel.x, 0)) * (onNegative ? -1.0 : 1.0);
    vec2 along = horizontal ? vec2(texel.x, 0) : vec2(0, texel.y);
    float edgeLuma = 0.5 * (m + (onNegative ? negative : positive));
    float endGradient = 0.25 * max(negativeGradient, positiveGradient);

    vec2 edgeUv = uv + across * 0.5;
    vec2 uvA = edgeUv;
    vec2 uvB = edgeUv;
    float endA = 0.0;
    float endB = 0.0;
    bool doneA = false;
    bool doneB = false;
    for (int i = 0; i < STEPS && !(doneA && doneB); ++i)
    {
        if (!doneA)
        {
            uvA -= along * STEP_SIZE[i];
            endA = LumaAt(uvA) - edgeLuma;
            doneA = abs(endA) >= endGradient;
        }
        if (!doneB)
        {
            uvB += along * STEP_SIZE[i];
            endB = LumaAt(uvB) - edgeLuma;
            doneB = abs(endB) >= endGradient;
        }
    }

    float distanceA = horizontal ? uv.x - uvA.x : uv.y - uvA.y;
    float distanceB = horizontal ? uvB.x - uv.x : uvB.y - uv.y;
    bool closerA = distanceA < distanceB;
    // only when the edge ends the other way than the pixel is, otherwise the pixel is on the good side
    bool inside = ((closerA ? endA : endB) < 0.0) != (m - edgeLuma < 0.0);
    float edgeOffset = inside ? 0.5 - min(distanceA, distanceB) / (distanceA + distanceB) : 0.0;

    // details thinner than a pixel
    float average = (2.0 * (n + s + w + e) + nw + ne + sw + se) / 12.0;
    float detail = smoothstep(0.0, 1.0, clamp(abs(average - m) / range, 0.0, 1.0));
    float offset = max(edgeOffset, detail * detail * subpixel);

    FragColor = vec4(SCENE(uv + across * offset).rgb, center.a);
}
