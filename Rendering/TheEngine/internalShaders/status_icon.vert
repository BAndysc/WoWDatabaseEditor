#version 450
#include "theengine.cginc"

// Camera-facing billboard for NPC status icons (quest !, quest ?, gossip, AI...) drawn above the
// nameplate. World-sized like the name text; when an NPC has several icons they are laid out
// horizontally, centered above the anchor. Per instance: model = translation to the anchor point,
// drawDataX = icon type | color of a quest mark << 8 (drawn procedurally in status_icon.frag), drawDataY = slot index | total icons on this NPC << 8,
// drawDataZ = how much higher than the anchor it is (float), drawDataW = range of sizes of labels (labelScale).

layout(location = 0) out vec2 TexCoords;
layout(location = 1) flat out int vIconType;

const float IconSize = 0.55;     // world height/width of one icon
const float IconSpacing = 0.6; // horizontal step between icons of one NPC

void main()
{
    VERTEX_SETUP_INSTANCING;
    vIconType = drawDataX;

    // anchor -> view space; the quad offsets are added in view space (rotation-free), so the
    // quad always faces the camera - same technique as world_text.vert / gizmo_icon.vert
    vec4 viewCenter = view * model * vec4(0.0, 0.0, 0.0, 1.0);
    // stays right above the name, but gets smaller with the distance for longer than it does
    float clipW = (projection * viewCenter).w;
    vec2 range = unpackHalf2x16(uint(drawDataW));
    float labels = labelScale(clipW, drawDataW);
    float scale = labelScale(clipW, int(packHalf2x16(vec2(range.x * 0.6, range.y))));
    float x = (float(drawDataY & 0xFF) - float((drawDataY >> 8) - 1) * 0.5) * IconSpacing;
    // position is a [-0.5, 0.5]^2 quad; +0.5 on y puts the icon's bottom edge at the anchor
    vec4 viewPos = viewCenter + vec4((position.x * IconSize + x) * scale, (position.y + 0.5) * IconSize * scale + intBitsToFloat(drawDataZ) * labels, 0.0, 0.0);
    gl_Position = projection * viewPos;
    TexCoords = uv1;
}
