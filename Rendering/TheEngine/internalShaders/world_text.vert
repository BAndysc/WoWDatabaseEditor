#version 450
#include "theengine.cginc"

// Labels in the world (names, speech bubbles): every glyph and every box is one instance. They always face the camera.

layout(std430, set = 1, binding = 1) readonly buffer glpyhUVs { vec4 glyphUvArr[]; };
layout(std430, set = 1, binding = 2) readonly buffer glyphPositions { vec4 glyphPosArr[]; };

layout(location = 0) out vec2 TexCoords;
layout(location = 1) flat out vec4 vColor;
layout(location = 2) flat out vec4 vBorderColor;
layout(location = 3) flat out int vFlags;
layout(location = 4) out vec2 vLocal;      // from the bottom left corner of the quad, in units of the label
layout(location = 5) flat out vec2 vSize;
layout(location = 6) flat out vec3 vAnchor; // screen uv and depth of the place the label belongs to

vec4 unpackColor(int color)
{
    return unpackUnorm4x8(uint(color));
}

void main()
{
    VERTEX_SETUP_INSTANCING;
    vec4 glyphUv = glyphUvArr[gl_InstanceIndex];
    vec4 rect = glyphPosArr[gl_InstanceIndex]; // left, bottom (positive = down), width, height

    // drawData: color, flags (see world_text.frag), border color, range of sizes (see labelScale)
    vColor = unpackColor(drawDataX);
    vFlags = drawDataY;
    vBorderColor = unpackColor(drawDataZ);
    vSize = rect.zw;
    vLocal = position.xy * rect.zw;

    vec4 anchor = view * model * vec4(0.0, 0.0, 0.0, 1.0);
    float scale = labelScale((projection * anchor).w, drawDataW);
    vec2 offset = vLocal + vec2(rect.x, -rect.y);
    gl_Position = projection * (anchor + vec4(offset * scale, 0.0, 0.0));
    TexCoords = uv1 * glyphUv.zw + glyphUv.xy;

    // a bit closer to the camera, so that the thing which has the label doesn't hide it
    vec4 anchorClip = projection * (anchor + vec4(0.0, 0.0, 0.5, 0.0));
    vec3 anchorNdc = anchorClip.xyz / anchorClip.w;
    vAnchor = anchorClip.w > 0.0 ? vec3(anchorNdc.x * 0.5 + 0.5, 0.5 - anchorNdc.y * 0.5, anchorNdc.z) : vec3(-1.0);
}
