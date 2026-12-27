#version 450
#include "../internalShaders/theengine.cginc"

// Quads of the weather, each made from its number alone. Must match WeatherSystem.Layer.
layout(std430, set = 1, binding = 1) readonly buffer WeatherLayer
{
    vec4 layerBox; // w: how much they sway
    vec4 layerOffset; // how far they have come, w: the kind of the picture
    vec4 layerVelocity; // w: how long a streak is
    vec4 layerColor;
    vec4 layerLook; // x: width, y: time of the sway, z: how much the light counts, w: seed
};
// how high the ground and the roofs are, a square of cells around the camera (WeatherCover)
layout(std430, set = 1, binding = 2) readonly buffer WeatherCover { vec4 coverHeights[]; };

#define COVER_SIZE 32
#define COVER_CELL 2.0

layout(location = 0) out vec4 vColor;
layout(location = 1) out vec2 vUV;
layout(location = 2) flat out int vPicture;

vec3 hash3(uvec3 v)
{
    v = v * 1664525u + 1013904223u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    v ^= v >> 16u;
    v.x += v.y * v.z; v.y += v.z * v.x; v.z += v.x * v.y;
    return vec3(v & 0xFFFFFFu) / float(0x1000000);
}

float coverAt(vec2 place)
{
    ivec2 cell = ivec2(floor(place / COVER_CELL)) & (COVER_SIZE - 1);
    int slot = cell.y * COVER_SIZE + cell.x;
    return coverHeights[slot / 4][slot % 4];
}

void main()
{
    const int corners[6] = int[6](0, 1, 2, 0, 2, 3);
    const vec2 uvs[4] = vec2[4](vec2(0.0, 0.0), vec2(1.0, 0.0), vec2(1.0, 1.0), vec2(0.0, 1.0));
    uint number = uint(gl_VertexIndex / 6);
    vec2 uv = uvs[corners[gl_VertexIndex % 6]];
    vec3 random = hash3(uvec3(number, uint(layerLook.w), 7u));
    vec3 random2 = hash3(uvec3(number, uint(layerLook.w), 91u));

    vec3 lowest = cameraPos.xyz - layerBox.xyz * vec3(0.5, 0.5, 0.4);
    vec3 place = lowest + mod(random * layerBox.xyz + layerOffset.xyz - lowest, layerBox.xyz);
    float phase = random2.x * 2.0 * PI;
    place.xy += layerBox.w * vec2(sin(layerLook.y * (0.8 + random2.y) + phase), cos(layerLook.y * (0.7 + random2.z) + phase));

    vec3 toCamera = cameraPos.xyz - place;
    float away = length(toCamera);
    vPicture = int(layerOffset.w);

    float alpha = layerColor.a;
    // no edge of the box may be seen
    alpha *= 1.0 - smoothstep(layerBox.x * 0.3, layerBox.x * 0.48, length(toCamera.xy));
    float width = layerLook.x;
    if (vPicture == 2)
        alpha *= smoothstep(1.0, 7.0, away); // a cloud of dust right at the eye would cover all
    else
    {
        alpha *= smoothstep(0.4, 1.6, away);
        // thinner than a pixel: as wide as one, but fainter
        float pixel = 2.0 * away / (abs(projection[1][1]) * screenHeight);
        width *= 0.7 + 0.6 * random2.y;
        alpha *= min(1.0, width / pixel);
        width = max(width, pixel);
    }

    if (alpha < 0.004 || place.z < coverAt(place.xy))
    {
        gl_Position = vec4(0.0, 0.0, -1.0, 1.0); // all the corners in one place: nothing is drawn
        vColor = vec4(0.0);
        vUV = vec2(0.0);
        return;
    }

    if (layerVelocity.w > 0.0)
    {
        vec3 along = normalize(layerVelocity.xyz);
        vec3 side = normalize(cross(along, toCamera));
        place += side * (uv.x - 0.5) * width - along * uv.y * layerVelocity.w * (0.7 + 0.6 * random2.z);
    }
    else
        place += (viewInv[0].xyz * (uv.x - 0.5) + viewInv[1].xyz * (uv.y - 0.5)) * width * (vPicture == 2 ? 0.7 + random2.y : 1.0);

    vec3 light = clamp(ambientColor.rgb + lightColor * lightIntensity * 0.6 + secondaryLightColor * secondaryLightIntensity * 0.6, 0.0, 1.0);
    vColor = vec4(layerColor.rgb * mix(vec3(1.0), light, layerLook.z), alpha);
    vUV = uv;
    gl_Position = projection * view * vec4(place, 1.0);
}
