#version 450
#extension GL_EXT_nonuniform_qualifier : require
// bindless: the font atlas arrives as a packed index in the material data (fontIndex).
layout(set = 2, binding = 0) uniform texture2D bindlessTextures[16384];
layout(set = 2, binding = 1) uniform sampler bindlessSamplers[128];
#define SAMPLE_BINDLESS(idx, uv) texture(sampler2D(bindlessTextures[nonuniformEXT(uint(idx) & 0xFFFFFu)], bindlessSamplers[nonuniformEXT(uint(idx) >> 20u)]), uv)

layout(location = 0) out vec4 FragColor;

layout(location = 0) in vec2 TexCoords;
layout(location = 1) flat in vec4 vColor;

// world text uses the shared SdfMaterialData_t UBO only for fontIndex; the fill color arrives per
// glyph through vColor (packed in drawDataX, unpacked in world_text.vert). Mode is unused here.
layout(std140, set = 1, binding = 0) uniform MaterialData
{
    vec4 fillColor;
    int mode;
    int fontIndex;
};

void main()
{
    float u_gamma = 0.03;
    float t = SAMPLE_BINDLESS(fontIndex, vec2(TexCoords.x, TexCoords.y)).a;

    float edge = smoothstep(0.25 - u_gamma, 0.25 + u_gamma, t); // outer edge of the dark outline
    float fill = smoothstep(0.45 - u_gamma, 0.45 + u_gamma, t); // the colored glyph body

    // atlas texels per screen pixel (the font is a 40px SDF, 50px line height): ~5 = 10px text, ~10 = 5px text.
    // A small label's glyph body blurs away in the mips while the outline band stays - far NPC names were drawn as
    // black boxes. Readable sizes are unchanged; smaller text loses the outline, unreadably small text fades out.
    ivec2 atlasSize = textureSize(sampler2D(bindlessTextures[nonuniformEXT(uint(fontIndex) & 0xFFFFFu)],
                                            bindlessSamplers[nonuniformEXT(uint(fontIndex) >> 20u)]), 0);
    vec2 texelsPerPixel2 = fwidth(TexCoords) * vec2(atlasSize);
    float texelsPerPixel = max(texelsPerPixel2.x, texelsPerPixel2.y);
    float outlineAmount = 1.0 - smoothstep(3.0, 6.0, texelsPerPixel);
    float visible = 1.0 - smoothstep(8.0, 12.0, texelsPerPixel);

    float alpha = mix(fill * vColor.a, mix(edge, vColor.a, fill), outlineAmount) * visible;
    FragColor = vec4(vColor.rgb * mix(1.0, fill, outlineAmount), alpha);
}
