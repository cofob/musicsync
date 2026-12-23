#pragma once

// Keep the level and the current frame share in a single 1x1 target.
// Two bytes per value keep the Apple algorithm on baseline GLES 3.0
// devices, including those without renderable floating point textures.
namespace milk::gles {
// Four bilinear taps cover a 4x4 area at integer scales. Only this
// reduced meter image needs a mip chain in the automatic mobile path.
inline constexpr char meterFS[] = R"(#version 300 es
precision highp float;
in vec2 uv;
uniform highp sampler2D image;
out vec4 result;
void main() {
    vec2 d = 1. / vec2(textureSize(image,0));
    vec2 e = vec2(d.x,-d.y);
    result = .25 * (texture(image,uv+d) + texture(image,uv-d)
                  + texture(image,uv+e) + texture(image,uv-e));
})";
inline constexpr char levelFS[] = R"(#version 300 es
precision highp float;
uniform highp sampler2D image, previous;
uniform int mipLevel;
uniform float stepSize;
uniform bool first;
out vec4 result;
vec2 encode(float value) {
    float v = round(clamp(value,0.,1.) * 65535.);
    return vec2(floor(v / 256.), mod(v,256.)) / 255.;
}
void main() {
    float mean = dot(texelFetch(image,ivec2(0),mipLevel).rgb,vec3(.2126,.7152,.0722));
    vec2 bytes = texelFetch(previous,ivec2(0),0).rg;
    float last = dot(bytes,vec2(256.,1.)) * (255. / 65535.);
    float delta = mean - last;
    float share = !first && abs(delta) > stepSize ? stepSize / abs(delta) : 1.;
    result = vec4(encode(last + share * delta),encode(share));
})";
inline constexpr char limitFS[] = R"(#version 300 es
precision highp float;
uniform highp sampler2D image, previous, level;
out vec4 result;
void main() {
    vec2 bytes = texelFetch(level,ivec2(0),0).ba;
    float share = dot(bytes,vec2(256.,1.)) * (255. / 65535.);
    ivec2 p = ivec2(gl_FragCoord.xy);
    result = mix(texelFetch(previous,p,0),texelFetch(image,p,0),share);
})";
}
