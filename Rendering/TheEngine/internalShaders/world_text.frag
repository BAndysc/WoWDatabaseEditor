#version 450
#extension GL_EXT_nonuniform_qualifier : require
layout(set = 2, binding = 0) uniform texture2D bindlessTextures[16384];
layout(set = 2, binding = 1) uniform sampler bindlessSamplers[128];
#define SAMPLER(idx) sampler2D(bindlessTextures[nonuniformEXT(uint(idx) & 0xFFFFFu)], bindlessSamplers[nonuniformEXT(uint(idx) >> 20u)])

layout(location = 0) out vec4 FragColor;

layout(location = 0) in vec2 TexCoords;
layout(location = 1) flat in vec4 vColor;
layout(location = 2) flat in vec4 vBorderColor;
layout(location = 3) flat in int vFlags;
layout(location = 4) in vec2 vLocal;
layout(location = 5) flat in vec2 vSize;
layout(location = 6) flat in vec3 vAnchor;

layout(std140, set = 1, binding = 0) uniform MaterialData
{
    int fontIndex;
    int depthIndex;   // of the scene
    float depthScale; // the part of the depth texture which is in use
    int padding;
};

const int FLAG_BOX = 1;
const int FLAG_TAIL = 2;
const int FLAG_HIDDEN_BY_WORLD = 4;

// keep in sync with UIManager
const float TAIL_HEIGHT = 0.13;
const float TAIL_HALF_WIDTH = 0.09;
const float CORNER_RADIUS = 0.11;
const float BORDER = 0.018;

float sdRoundedBox(vec2 p, vec2 halfSize, float radius)
{
    vec2 q = abs(p) - halfSize + radius;
    return length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - radius;
}

// symmetrical, the tip in (0, 0), the base above it
float sdTail(vec2 p, vec2 size)
{
    p.x = abs(p.x);
    vec2 a = p - size * clamp(dot(p, size) / dot(size, size), 0.0, 1.0);
    vec2 b = p - vec2(min(p.x, size.x), size.y);
    float s = max(p.x * size.y - p.y * size.x, p.y - size.y);
    return sqrt(min(dot(a, a), dot(b, b))) * sign(s);
}

vec4 box()
{
    float tail = (vFlags & FLAG_TAIL) != 0 ? TAIL_HEIGHT : 0.0;
    vec2 halfSize = vec2(vSize.x, vSize.y - tail) * 0.5;
    vec2 center = vec2(halfSize.x, tail + halfSize.y);
    float d = sdRoundedBox(vLocal - center, halfSize, min(CORNER_RADIUS, halfSize.y));
    if (tail > 0.0) // goes a bit into the box, so that there is no border between them
        d = min(d, sdTail(vec2(vLocal.x - halfSize.x, vLocal.y), vec2(TAIL_HALF_WIDTH, TAIL_HEIGHT) * 1.3));
    float aa = max(fwidth(vLocal.y), 1e-5) * 0.75;
    float border = max(BORDER, aa * 1.5); // at least about a pixel
    vec4 color = mix(vColor, vBorderColor, smoothstep(-border - aa, -border + aa, d) * vBorderColor.a);
    color.a *= 1.0 - smoothstep(-aa, aa, d);
    return color;
}

vec4 glyph()
{
    // a distance field: 0.5 = the edge of the glyph
    float t = texture(SAMPLER(fontIndex), TexCoords).a;
    float width = clamp(fwidth(t) * 0.7, 0.01, 0.2);
    float fill = smoothstep(0.48 - width, 0.48 + width, t);
    float outline = smoothstep(0.28 - width, 0.28 + width, t);

    // texels of the 40 px font per pixel of the screen: small text loses its outline (it would be just
    // a dark smudge), text too small to be read fades out
    vec2 texels = fwidth(TexCoords) * vec2(textureSize(SAMPLER(fontIndex), 0));
    float texelsPerPixel = max(texels.x, texels.y);
    float outlineAmount = (1.0 - smoothstep(3.5, 6.0, texelsPerPixel)) * vBorderColor.a;
    float visible = 1.0 - smoothstep(8.0, 12.0, texelsPerPixel);

    outline = max(outline * outlineAmount, fill);
    return vec4(mix(vBorderColor.rgb, vColor.rgb, mix(1.0, fill, outlineAmount)), outline * vColor.a * visible);
}

// how much of the place which has the label can be seen: the label goes away as a whole, it isn't cut
float anchorVisibility()
{
    if ((vFlags & FLAG_HIDDEN_BY_WORLD) == 0 || any(lessThan(vAnchor.xy, vec2(0.0))) || any(greaterThan(vAnchor.xy, vec2(1.0))))
        return 1.0;
    const vec2 offsets[5] = vec2[](vec2(0.0), vec2(-6.0, 0.0), vec2(6.0, 0.0), vec2(0.0, -6.0), vec2(0.0, 6.0));
    vec2 size = vec2(textureSize(SAMPLER(depthIndex), 0)) * depthScale;
    float visible = 0.0;
    for (int i = 0; i < 5; ++i)
    {
        ivec2 texel = ivec2(clamp(vAnchor.xy * size + offsets[i], vec2(0.0), size - 1.0));
        visible += texelFetch(SAMPLER(depthIndex), texel, 0).r >= vAnchor.z ? 0.2 : 0.0;
    }
    return smoothstep(0.1, 0.7, visible);
}

void main()
{
    FragColor = (vFlags & FLAG_BOX) != 0 ? box() : glyph();
    FragColor.a *= anchorVisibility();
    if (FragColor.a <= 0.0)
        discard;
}
