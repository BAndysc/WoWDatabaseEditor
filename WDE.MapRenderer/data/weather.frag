#version 450
#include "../internalShaders/theengine.cginc"

layout(location = 0) in vec4 vColor;
layout(location = 1) in vec2 vUV;
layout(location = 2) flat in int vPicture;
layout(location = 0) out vec4 FragColor;

void main()
{
    float shape;
    if (vPicture == 0) // a streak: thickest in the middle, thin at both ends
        shape = (1.0 - abs(vUV.x * 2.0 - 1.0) * 0.6) * smoothstep(0.0, 0.25, vUV.y) * smoothstep(1.0, 0.4, vUV.y);
    else
    {
        float away = length(vUV * 2.0 - 1.0);
        shape = vPicture == 1 ? smoothstep(1.0, 0.35, away) : pow(max(1.0 - away, 0.0), 1.5);
    }
    FragColor = vec4(vColor.rgb, vColor.a * shape);
}
