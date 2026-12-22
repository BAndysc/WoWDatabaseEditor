#version 450
#include "theengine.cginc"

// Ground truth ambient occlusion (Jimenez et al. 2016): in a few directions around the pixel finds how high the
// surroundings reach and integrates the light which still gets between them. Calculated in half of the resolution
// from the depth of the opaque scene, blurred without crossing edges, and multiplied into the scene.

layout(location = 0) out vec4 FragColor;

layout(std140, set = 1, binding = 0) uniform MaterialData
{
    int pass; // AmbientOcclusionManager.Pass
    int depthIndex;
    int occlusionIndex;
    float radius;      // in yards
    ivec2 fullSize;    // the part of the depth in use
    ivec2 halfSize;    // the same for the occlusion
    float intensity;
    float fadeDistance;
    int padding0;
    int padding1;
};

const int PASS_OCCLUSION = 0;
const int PASS_BLUR_HORIZONTAL = 1;
const int PASS_BLUR_VERTICAL = 2;
const int PASS_APPLY = 3;

const int SLICES = 3;
const int STEPS = 5;
const float MAX_RADIUS_PIXELS = 80.0;
const int BLUR_RADIUS = 4;

#define FETCH(idx, texel) texelFetch(sampler2D(bindlessTextures[nonuniformEXT(uint(idx) & 0xFFFFFu)], bindlessSamplers[nonuniformEXT(uint(idx) >> 20u)]), texel, 0)

float fetchDepth(ivec2 texel)
{
    return FETCH(depthIndex, clamp(texel, ivec2(0), fullSize - 1)).r;
}

// one texel of the occlusion stands for 2x2 of the depth
float fetchHalfDepth(ivec2 texel)
{
    return fetchDepth(clamp(texel, ivec2(0), halfSize - 1) * 2);
}

// 1 / distance along the view direction: unlike the distance, it changes linearly over a flat surface
float inverseDistance(float depth)
{
    return depth * projectionInv[2][3] + projectionInv[3][3];
}

vec3 viewPosition(ivec2 texel, float depth)
{
    vec2 uv = (vec2(texel) + 0.5) / vec2(fullSize);
    vec4 position = projectionInv * vec4(uv.x * 2.0 - 1.0, 1.0 - 2.0 * uv.y, depth, 1.0);
    return position.xyz / position.w;
}

vec3 viewPosition(ivec2 texel)
{
    texel = clamp(texel, ivec2(0), fullSize - 1);
    return viewPosition(texel, fetchDepth(texel));
}

// from the neighbours which are on the same surface
vec3 viewNormal(ivec2 texel, vec3 center)
{
    vec3 left = center - viewPosition(texel - ivec2(1, 0));
    vec3 right = viewPosition(texel + ivec2(1, 0)) - center;
    vec3 up = center - viewPosition(texel - ivec2(0, 1));
    vec3 down = viewPosition(texel + ivec2(0, 1)) - center;
    // there is only one neighbour at the edge of the screen
    bool useLeft = texel.x > 0 && (texel.x + 1 >= fullSize.x || abs(left.z) < abs(right.z));
    bool useUp = texel.y > 0 && (texel.y + 1 >= fullSize.y || abs(up.z) < abs(down.z));
    vec3 dx = useLeft ? left : right;
    vec3 dy = useUp ? up : down;
    vec3 normal = normalize(cross(dx, dy));
    return dot(normal, center) > 0.0 ? -normal : normal;
}

float interleavedGradientNoise(vec2 pixel)
{
    return fract(52.9829189 * fract(dot(pixel, vec2(0.06711056, 0.00583715))));
}

float horizon(ivec2 texel, vec3 center, vec3 viewDir, float lowest, float current)
{
    if (any(lessThan(texel, ivec2(0))) || any(greaterThanEqual(texel, fullSize)))
        return current; // nobody knows what is there
    vec3 delta = viewPosition(texel) - center;
    float distanceToIt = length(delta);
    float cosine = dot(delta / max(distanceToIt, 1e-4), viewDir);
    // what is far doesn't count: fades out in the outer part of the radius
    float weight = clamp((1.0 - distanceToIt / radius) * 2.0, 0.0, 1.0);
    return max(current, mix(lowest, cosine, weight));
}

float occlusion()
{
    ivec2 texel = ivec2(gl_FragCoord.xy) * 2;
    float depth = fetchDepth(texel);
    if (depth >= 1.0)
        return 1.0;

    vec3 center = viewPosition(texel, depth);
    float dist = -center.z;
    float radiusPixels = radius * abs(projection[1][1]) * 0.5 * float(fullSize.y) / dist;
    // too far for the effect to be bigger than a few pixels
    float fade = smoothstep(4.0, 10.0, radiusPixels) * (1.0 - smoothstep(fadeDistance * 0.6, fadeDistance, dist));
    if (fade <= 0.0)
        return 1.0;
    radiusPixels = min(radiusPixels, MAX_RADIUS_PIXELS * 2.0);

    vec3 normal = viewNormal(texel, center);
    vec3 viewDir = normalize(-center);
    center += normal * dist * 0.0015; // the precision of the depth

    float noiseSlice = interleavedGradientNoise(floor(gl_FragCoord.xy));
    float noiseStep = interleavedGradientNoise(floor(gl_FragCoord.xy) + vec2(47.0, 17.0));

    float visibility = 0.0;
    for (int slice = 0; slice < SLICES; ++slice)
    {
        float phi = (float(slice) + noiseSlice) * PI / float(SLICES);
        vec3 direction = vec3(cos(phi), sin(phi), 0.0);
        vec2 screenDirection = vec2(direction.x, -direction.y);

        vec3 tangent = direction - dot(direction, viewDir) * viewDir;
        vec3 axis = normalize(cross(tangent, viewDir));
        vec3 projectedNormal = normal - axis * dot(normal, axis);
        float projectedLength = max(length(projectedNormal), 1e-4);
        float cosNormal = clamp(dot(projectedNormal, viewDir) / projectedLength, 0.0, 1.0);
        float n = sign(dot(tangent, projectedNormal)) * acos(cosNormal);

        float lowest0 = cos(n + PI * 0.5);
        float lowest1 = cos(n - PI * 0.5);
        float cos0 = lowest0;
        float cos1 = lowest1;
        for (int i = 0; i < STEPS; ++i)
        {
            float t = (float(i) + fract(noiseStep + float(slice) * 0.618034)) / float(STEPS);
            // denser near the pixel
            ivec2 offset = ivec2(round(screenDirection * max(t * t * radiusPixels, float(i) + 1.5)));
            cos0 = horizon(texel + offset, center, viewDir, lowest0, cos0);
            cos1 = horizon(texel - offset, center, viewDir, lowest1, cos1);
        }

        float h0 = -acos(clamp(cos1, -1.0, 1.0));
        float h1 = acos(clamp(cos0, -1.0, 1.0));
        float arc0 = (cosNormal + 2.0 * h0 * sin(n) - cos(2.0 * h0 - n)) * 0.25;
        float arc1 = (cosNormal + 2.0 * h1 * sin(n) - cos(2.0 * h1 - n)) * 0.25;
        visibility += projectedLength * (arc0 + arc1);
    }
    visibility = clamp(visibility / float(SLICES), 0.03, 1.0);
    return mix(1.0, visibility, fade);
}

// 1 when both places are on one surface
float sameSurface(float expected, float actual)
{
    // difference of distances relative to the distance
    return clamp(1.0 - abs(actual / expected - 1.0) * 60.0, 0.0, 1.0);
}

// How much of the surroundings is one surface. Between leaves and blades of grass it is next to none, and which of
// them a pixel shows changes with every move of the camera: what is calculated there is noise, not a shape.
float continuity(ivec2 texel, float depth)
{
    float center = inverseDistance(depth);
    float sum = 0.0;
    for (int i = 0; i < 4; ++i)
    {
        ivec2 offset = i == 0 ? ivec2(1, 0) : i == 1 ? ivec2(0, 1) : i == 2 ? ivec2(1, 1) : ivec2(1, -1);
        // a flat surface has its center exactly between its sides
        float sides = (inverseDistance(fetchHalfDepth(texel + offset * 2)) + inverseDistance(fetchHalfDepth(texel - offset * 2))) * 0.5;
        sum += sameSurface(center, sides);
    }
    return sum * 0.25;
}

// x = occlusion, y = continuity
vec2 blur(ivec2 direction)
{
    ivec2 texel = ivec2(gl_FragCoord.xy);
    float depth = fetchHalfDepth(texel);
    if (depth >= 1.0)
        return FETCH(occlusionIndex, texel).rg;
    float center = inverseDistance(depth);
    float toNext = inverseDistance(fetchHalfDepth(texel + direction)) - center;
    float fromPrevious = center - inverseDistance(fetchHalfDepth(texel - direction));
    float slope = abs(toNext) < abs(fromPrevious) ? toNext : fromPrevious;

    float sum = 0.0;
    float weights = 0.0;
    vec2 sumOfAll = vec2(0.0);
    float weightsOfAll = 0.0;
    for (int i = -BLUR_RADIUS; i <= BLUR_RADIUS; ++i)
    {
        ivec2 other = clamp(texel + direction * i, ivec2(0), halfSize - 1);
        float value = FETCH(occlusionIndex, other).r;
        float weight = exp(-float(i * i) / 10.0);
        sumOfAll += FETCH(occlusionIndex, clamp(texel + direction * i * 2, ivec2(0), halfSize - 1)).rg * weight;
        weightsOfAll += weight;
        weight *= sameSurface(center + slope * float(i), inverseDistance(fetchHalfDepth(other)));
        sum += value * weight;
        weights += weight;
    }
    sumOfAll /= weightsOfAll;
    // too few neighbours on the same surface to get rid of the noise: everything around counts then,
    // also twice as far
    float same = smoothstep(0.25, 0.75, sumOfAll.y);
    return vec2(mix(sumOfAll.x, sum / max(weights, 1e-4), same), sumOfAll.y);
}

vec2 upscaled(ivec2 texel, float depth)
{
    float center = inverseDistance(depth);
    ivec2 base = texel / 2;
    vec2 between = vec2(texel - base * 2) * 0.5;
    vec2 sum = vec2(0.0);
    float weights = 0.0;
    vec2 sumOfAll = vec2(0.0);
    for (int y = 0; y <= 1; ++y)
    {
        for (int x = 0; x <= 1; ++x)
        {
            ivec2 other = clamp(base + ivec2(x, y), ivec2(0), halfSize - 1);
            vec2 value = FETCH(occlusionIndex, other).rg;
            vec2 near = mix(1.0 - between, between, vec2(x, y));
            float weight = near.x * near.y;
            sumOfAll += value * weight;
            weight *= sameSurface(center, inverseDistance(fetchHalfDepth(other))) + 0.001;
            sum += value * weight;
            weights += weight;
        }
    }
    return mix(sumOfAll, sum / weights, smoothstep(0.25, 0.75, sumOfAll.y));
}

// how much of the effect is left where nothing is a surface
const float FOLIAGE_INTENSITY = 0.5;
const float DEEPEST = 0.3;

float finalOcclusion()
{
    ivec2 texel = ivec2(gl_FragCoord.xy);
    float depth = fetchDepth(texel);
    if (depth >= 1.0)
        return 1.0;
    vec2 calculated = upscaled(texel, depth);
    float result = pow(calculated.x, intensity * mix(FOLIAGE_INTENSITY, 1.0, smoothstep(0.25, 0.75, calculated.y)));
    // some light bounces into the deepest places too: never black
    result = sqrt((result * result + DEEPEST * DEEPEST) / (1.0 + DEEPEST * DEEPEST));
    // the fog is over it
    float fog = fogEnabled * clamp((length(viewPosition(texel, depth)) - fogStart) / (fogEnd - fogStart), 0.0, 1.0);
    return mix(result, 1.0, fog);
}

void main()
{
    if (pass == PASS_OCCLUSION)
    {
        ivec2 texel = ivec2(gl_FragCoord.xy);
        FragColor = vec4(occlusion(), continuity(texel, fetchHalfDepth(texel)), 0.0, 1.0);
    }
    else if (pass == PASS_APPLY)
        FragColor = vec4(vec3(finalOcclusion()), 1.0);
    else
        FragColor = vec4(blur(pass == PASS_BLUR_HORIZONTAL ? ivec2(1, 0) : ivec2(0, 1)), 0.0, 1.0);
}
