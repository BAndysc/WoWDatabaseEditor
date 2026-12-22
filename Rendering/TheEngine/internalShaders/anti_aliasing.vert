#version 450
#include "theengine.cginc"

void main()
{
    gl_Position = vec4(position.x, position.y, 0.0, 1.0);
}
