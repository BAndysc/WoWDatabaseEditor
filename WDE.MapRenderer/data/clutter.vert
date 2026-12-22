#version 450
#include "../internalShaders/theengine.cginc"

layout(location = 1) out vec2 TexCoord;
layout(location = 2) out vec3 WorldPos;
layout(location = 3) flat out uint TextureIndex;
#ifndef DEPTH_PASS
layout(location = 4) out vec3 Normal;
layout(location = 5) out vec2 CellCoord;
layout(location = 6) flat out int instanceID;
#endif

void main()
{
    VERTEX_SETUP_INSTANCING;

    vec4 worldPos = model * vec4(position.xyz, 1.0);
    gl_Position = projection * view * worldPos;
    WorldPos = worldPos.xyz;
    TexCoord = uv1;
    TextureIndex = packUnorm4x8(color2);
#ifndef DEPTH_PASS
    Normal = normal;
    CellCoord = -position.yx * 0.03; // the cells are 100/3 yards wide
    instanceID = INSTANCE_SLOT;
#endif
}
