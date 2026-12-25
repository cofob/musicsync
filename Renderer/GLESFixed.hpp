#pragma once
#include "GPUModel.hpp"
#include <GLES3/gl3.h>
#include <cstdlib>
#include <cstring>
#include <string>

/// Shader text that calculates like the GPU that draws the reference pictures, on any GPU with OpenGL ES 3.
/// The rules are in "Fixed functions of the GPU" in PARITY.md.
namespace milk::gles::fixed {
inline bool& chosen() {
#ifdef __APPLE__
    // A process there has contexts with different profiles, each on one thread at a time.
    thread_local
#else
    static
#endif
    bool on = [] { const char* text = std::getenv("MILKDROP_EXACT"); return text && std::atoi(text) != 0; }();
    return on;
}
/// Whether the shaders calculate the picture of the original themselves. Without it, the GPU's own arithmetic decides the last bits.
inline bool enabled() { return chosen(); }
/// Chooses it for the process (on Apple's systems for the thread), in place of `MILKDROP_EXACT`. Call it before the first `GPU::initialize`.
inline void use(bool own) { chosen() = own; }
/// For a backend whose GPU cuts large triangles. It learns before the draws of a batch whether a corner is more than `reach` pixels
/// outside the picture.
inline void (*farCorners)(bool) = nullptr;
inline constexpr int reach = 4096;
/// Whether the name of the GPU has this text. In a browser it also has the interface below WebGL.
inline bool runsOn(const char* text) {
    const auto name = reinterpret_cast<const char*>(glGetString(GL_RENDERER));
    return name && std::strstr(name, text);
}
/// `MD_RAW`: the bits of a number. The compiler of NVIDIA for OpenGL gives `-floatBitsToInt(x)` for `floatBitsToInt(-x)` where it has
/// both x and -x, but not with `abs`.
inline const char* raw() {
    return runsOn("NVIDIA") && !runsOn("Direct3D") && !runsOn("Vulkan") ? "#define MD_RAW(x) (floatBitsToInt(abs(x)) | (floatBitsToInt(x) & ~0x7fffffff))\n"
        : "#define MD_RAW(x) floatBitsToInt(x)\n";
}
/// `MD_JOIN` and `MD_KEEP` of exactVersion() for WebGL 2 and OpenGL ES 3.0, which have no `fma` and no `precise`. Compilers may join
/// a product with a sum there, move the parts of a sum and leave out what a number cannot be, but not across whole numbers.
inline constexpr char keeping[] = R"(#define MD_EXACT
#define MD_KEEP(x) md_keep(x)
uniform highp int md_zero;
highp float md_keep(highp float x) { return intBitsToFloat(MD_RAW(x) ^ md_zero); }
highp vec2 md_keep(highp vec2 x) { return intBitsToFloat(MD_RAW(x) ^ md_zero); }
highp vec3 md_keep(highp vec3 x) { return intBitsToFloat(MD_RAW(x) ^ md_zero); }
highp vec4 md_keep(highp vec4 x) { return intBitsToFloat(MD_RAW(x) ^ md_zero); }
)";
/// For a GPU that rounds a product and a sum once (joinsItself). It does not where something else reads the product, so each line
/// hides its factor in another way. And of two products, it could join the other one.
inline constexpr char joiningItself[] = R"(#define MD_JOIN(a,b,c) md_join(a, b, c, __LINE__)
highp float md_join(highp float x, highp float y, highp float z, int line) { return md_keep(intBitsToFloat(MD_RAW(x) ^ (md_zero & line)) * y + md_keep(z)); }
highp vec2 md_join(highp vec2 x, highp vec2 y, highp vec2 z, int line) { return md_keep(intBitsToFloat(MD_RAW(x) ^ (md_zero & line)) * y + md_keep(z)); }
highp vec3 md_join(highp vec3 x, highp vec3 y, highp vec3 z, int line) { return md_keep(intBitsToFloat(MD_RAW(x) ^ (md_zero & line)) * y + md_keep(z)); }
highp vec4 md_join(highp vec4 x, highp vec4 y, highp vec4 z, int line) { return md_keep(intBitsToFloat(MD_RAW(x) ^ (md_zero & line)) * y + md_keep(z)); }
)";
/// For the others, with whole numbers. The compiler of Direct3D takes minutes for shaders with many of these, and the one of NVIDIA
/// for OpenGL makes mistakes in some.
inline constexpr char joining[] = R"(#define MD_JOIN(a,b,c) md_join(a, b, c)
highp uvec4 md_choose(highp uvec4 a, highp uvec4 b, bvec4 second) {
    highp uvec4 mask = uvec4(0) - uvec4(second);
    return (a & ~mask) | (b & mask);
}
// x * y + z, rounded once. A number below 2^-126 counts as 0.
highp vec4 md_join(highp vec4 x, highp vec4 y, highp vec4 z) {
    highp uvec4 a = floatBitsToUint(x), b = floatBitsToUint(y), c = floatBitsToUint(z);
    highp uvec4 ea = a >> 23 & 255u, eb = b >> 23 & 255u, ec = c >> 23 & 255u;
    highp uvec4 ma = (a & 0x7fffffu | 0x800000u) * uvec4(notEqual(ea, uvec4(0))), mb = (b & 0x7fffffu | 0x800000u) * uvec4(notEqual(eb, uvec4(0)));
    highp uvec4 mc = (c & 0x7fffffu | 0x800000u) * uvec4(notEqual(ec, uvec4(0)));
    // The product as high * 2^24 + low, then both numbers with 64 bits, whose first one is 0.
    highp uvec4 part = (ma & 4095u) * (mb >> 12) + (ma >> 12) * (mb & 4095u), low = (ma & 4095u) * (mb & 4095u) + ((part & 4095u) << 12);
    highp uvec4 high = (ma >> 12) * (mb >> 12) + (part >> 12) + (low >> 24);
    low &= 0xffffffu;
    highp uvec4 h1 = high << 6 | low >> 18, l1 = low << 14, h2 = mc << 7, l2 = uvec4(0);
    highp ivec4 e1 = ivec4(ea + eb) - 314, e2 = ivec4(ec) - 189;
    e1 -= 1000 * ivec4(equal(high | low, uvec4(0)));
    e2 -= 1000 * ivec4(equal(mc, uvec4(0)));
    // The one with the smaller power goes to the right. Its last bit tells of the bits that it loses.
    bvec4 less = lessThan(e1, e2);
    highp uvec4 h = md_choose(h1, h2, less), l = md_choose(l1, l2, less), hs = md_choose(h2, h1, less), ls = md_choose(l2, l1, less);
    highp uvec4 sign = md_choose(a ^ b, c, less) & 0x80000000u;
    highp uvec4 d = uvec4(min(abs(e1 - e2), 63)), rest = d & 31u;
    highp ivec4 e = max(e1, e2);
    bvec4 far = greaterThan(d, uvec4(31));
    ls = md_choose(ls, hs | uvec4(notEqual(ls, uvec4(0))), far);
    hs = md_choose(hs, uvec4(0), far);
    ls = ls >> rest | (hs << 1) << (31u - rest) | uvec4(notEqual((ls << 1) << (31u - rest), uvec4(0)));
    hs = hs >> rest;
    // The sum, or the difference with the sign of the larger one.
    bvec4 minus = notEqual((a ^ b ^ c) & 0x80000000u, uvec4(0));
    highp uvec4 swaps = uvec4(minus) * (uvec4(lessThan(h, hs)) | uvec4(equal(h, hs)) * uvec4(lessThan(l, ls)));
    highp uvec4 hb = md_choose(h, hs, notEqual(swaps, uvec4(0))), lb = md_choose(l, ls, notEqual(swaps, uvec4(0)));
    highp uvec4 hm = md_choose(hs, h, notEqual(swaps, uvec4(0))), lm = md_choose(ls, l, notEqual(swaps, uvec4(0)));
    sign ^= swaps << 31;
    highp uvec4 lo = md_choose(lb + lm, lb - lm, minus);
    highp uvec4 hi = md_choose(hb + hm + uvec4(lessThan(lo, lb)), hb - hm - uvec4(lessThan(lb, lm)), minus);
    // The first bit goes to the left end.
    bvec4 small = equal(hi, uvec4(0));
    hi = md_choose(hi, lo, small);
    lo = md_choose(lo, uvec4(0), small);
    e -= 32 * ivec4(small);
    highp uvec4 up = 158u - (floatBitsToUint(vec4(hi & ~(hi >> 1))) >> 23 & 255u);
    bvec4 none = equal(hi, uvec4(0));
    up = md_choose(up, uvec4(0), none);
    hi = hi << up | (lo >> 1) >> (31u - up);
    lo <<= up;
    e += 190 - ivec4(up);
    highp uvec4 last = hi & 255u, m = hi >> 8;
    m += uvec4(greaterThan(last, uvec4(128))) | uvec4(equal(last, uvec4(128))) & (uvec4(notEqual(lo, uvec4(0))) | m & 1u);
    highp uvec4 r = (uvec4(clamp(e, 0, 255)) << 23) + m - 0x800000u;
    r *= uvec4(greaterThanEqual(r, uvec4(0x800000))) * uvec4(greaterThanEqual(e, ivec4(0)));
    r = md_choose(min(r, uvec4(0x7f800000)) | sign, uvec4(0), none);
    // Without a product the sum is z. Infinity and what is not a number go the usual way.
    highp uvec4 first = max(ea, eb), finite = uvec4(notEqual(first, uvec4(255)));
    bvec4 usual = equal(finite * uvec4(notEqual(ec, uvec4(255))) * (high | low), uvec4(0));
    r = md_choose(r, floatBitsToUint(md_keep(md_keep(x * y) + z)), usual);
    // A product of numbers is one, also if it does not fit.
    return uintBitsToFloat(md_choose(r, c, equal(finite * ec, uvec4(255))));
}
highp vec3 md_join(highp vec3 x, highp vec3 y, highp vec3 z) { return md_join(vec4(x, 0.), vec4(y, 0.), vec4(z, 0.)).xyz; }
highp vec2 md_join(highp vec2 x, highp vec2 y, highp vec2 z) { return md_join(vec4(x, 0., 0.), vec4(y, 0., 0.), vec4(z, 0., 0.)).xy; }
highp float md_join(highp float x, highp float y, highp float z) { return md_join(vec4(x, 0., 0., 0.), vec4(y, 0., 0., 0.), vec4(z, 0., 0., 0.)).x; }
)";
/// Whether the GPU rounds `a * b + c` once by itself.
inline bool joinsItself() {
    static const bool result = [] {
        // A driver for Vulkan can calculate one line twice, once with one rounding and once with two, so a check does not help.
        if (runsOn("Vulkan")) return false;
        // Two roundings give another number for each of these.
        float numbers[3][4 * 8];
        uint32_t random = 1;
        const auto next = [&] {
            random = random * 1664525 + 1013904223;
            return std::ldexp(1 + float(random >> 9) / 8388608, int(random >> 4 & 7) - 3) * (random & 4 ? -1 : 1);
        };
        for (int i = 0; i < 4 * 8;) {
            const volatile float a = next(), b = next(), product = a * b, c = i % 3 ? next() : -product, sum = product + c;
            const float joined = std::fma(a, b, c);
            if (sum == joined) continue;
            numbers[0][i] = a;
            numbers[1][i] = b;
            numbers[2][i++] = c;
        }
        float wanted[4 * 8];
        for (int i = 0; i < 4 * 8; ++i) wanted[i] = std::fma(numbers[0][i], numbers[1][i], numbers[2][i]);
        const GLuint program = glCreateProgram();
        const auto add = [&](GLenum type, const char* text) {
            const GLuint shader = glCreateShader(type);
            const char* parts[] = {"#version 300 es\n", raw(), keeping, joiningItself, text};
            glShaderSource(shader, 5, parts, nullptr);
            glCompileShader(shader);
            glAttachShader(program, shader);
            glDeleteShader(shader);
        };
        add(GL_VERTEX_SHADER, "void main() { gl_Position = vec4(vec2((gl_VertexID << 1) & 2, gl_VertexID & 2) * 2. - 1., 0., 1.); }");
        add(GL_FRAGMENT_SHADER, R"(precision highp float;
uniform highp vec4 a[8], b[8], c[8], wanted[8];
out vec4 color;
void main() {
    int wrong = 0;
    for (int i = 0; i < 8; ++i) {
        // Also where something else reads the product, and for single numbers.
        vec4 product = MD_KEEP(a[i] * b[i]), joined = MD_JOIN(a[i], b[i], c[i]);
        wrong += int(any(notEqual(joined, wanted[i]))) + int(MD_JOIN(a[i].x, b[i].x, c[i].x) != wanted[i].x) + int(product == joined);
    }
    color = vec4(wrong == 0 ? 1. : 0.);
})");
        glLinkProgram(program);
        GLint made = 0;
        glGetProgramiv(program, GL_LINK_STATUS, &made);
        uint8_t color[4]{};
        if (made) {
            GLuint image, frame, vertices;
            glGenTextures(1, &image);
            glBindTexture(GL_TEXTURE_2D, image);
            glTexStorage2D(GL_TEXTURE_2D, 1, GL_RGBA8, 1, 1);
            glGenFramebuffers(1, &frame);
            glBindFramebuffer(GL_FRAMEBUFFER, frame);
            glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, image, 0);
            glGenVertexArrays(1, &vertices);
            glBindVertexArray(vertices);
            glViewport(0, 0, 1, 1);
            glUseProgram(program);
            const float* lists[] = {numbers[0], numbers[1], numbers[2], wanted};
            const char* names[] = {"a", "b", "c", "wanted"};
            for (int i = 0; i < 4; ++i) glUniform4fv(glGetUniformLocation(program, names[i]), 8, lists[i]);
            glDrawArrays(GL_TRIANGLES, 0, 3);
            glReadPixels(0, 0, 1, 1, GL_RGBA, GL_UNSIGNED_BYTE, color);
            glUseProgram(0);
            glBindVertexArray(0);
            glBindFramebuffer(GL_FRAMEBUFFER, 0);
            glBindTexture(GL_TEXTURE_2D, 0);
            glDeleteVertexArrays(1, &vertices);
            glDeleteFramebuffers(1, &frame);
            glDeleteTextures(1, &image);
        }
        glDeleteProgram(program);
        return color[0] == 255;
    }();
    return result;
}
/// Whether the shaders keep the order of the operations with the GPU's own functions, also without `precise`: the library for the web
/// asks for it, since WebGL 2 has no other way. The exact profile always does.
inline bool& keepsOrder() {
#ifdef __APPLE__
    thread_local
#else
    static
#endif
    bool on = false;
    return on;
}
/// The functions of the shader language that the GPU approximates, with integers only.
inline constexpr char functions[] = R"(
precision highp float;
precision highp int;
precision highp sampler2D;
uniform highp isampler2D md_curves;
uniform highp usampler2D md_squares;
#if __VERSION__ >= 310
#define md_msb findMSB
#else
int md_msb(int x) { return x == 0 ? -1 : (floatBitsToInt(float(x & ~(x >> 1))) >> 23) - 127; }
#endif
// The bits of x. A compiler of NVIDIA mixes `floatBitsToInt(-x)` up with `-floatBitsToInt(x)` where it calculated -x already, but not
// with `abs`.
int md_bits(float x) { return floatBitsToInt(abs(x)) | (floatBitsToInt(x) & ~0x7fffffff); }
ivec2 md_bits(vec2 x) { return floatBitsToInt(abs(x)) | (floatBitsToInt(x) & ~0x7fffffff); }
// high * 2^bits + low, cut to 24 bits, in units of high.
float md_cut(int high, int low, int bits) {
    int extra = md_msb(high) + bits - 23;
    if (extra >= bits) { high &= -1 << (extra - bits); low = 0; }
    else if (extra > 0) low &= -1 << extra;
    return float(high) + float(low) * intBitsToFloat((127 - bits) << 23);
}
// The parabola of a segment: the whole part and 17 bits after the point.
ivec2 md_curve(int row, int x) {
    ivec4 c = texelFetch(md_curves, ivec2(row & 63, row >> 6), 0);
    int square = int(texelFetch(md_squares, ivec2(x & 511, x >> 9), 0).r);
    int high = c.z * (x >> 8);
    int low = c.y + ((high & 511) << 8) + c.z * (x & 255) + c.w * square;
    return ivec2(c.x + (high >> 9) + (low >> 17), low & 0x1ffff);
}
float md_fixInverse(float v) {
    int u = md_bits(v), e = u >> 23 & 255, m = u & 0x7fffff;
    int y = m == 0 ? 0x1000000 : md_curve(m >> 16, (m & 65535) << 1).x;
    int r = max((253 - e) * 0x800000 + (y - 0x800000), 0);
    r = r < 0x800000 ? 0 : r;
    r = e == 0 ? 0x7f800000 : e == 255 ? (m == 0 ? 0 : 0x7fc00000) : r;
    return intBitsToFloat(r | (u & ~0x7fffffff));
}
float md_fixRoot(float v) {
    int u = md_bits(v), e = u >> 23 & 255, m = u & 0x7fffff, x = e - 127, odd = x & 1;
    int y = (m | odd) == 0 ? 0x1000000 : md_curve(128 + 64 * odd + (m >> 17), m & 0x1ffff).x;
    int r = (126 - (x >> 1)) * 0x800000 + (y - 0x800000);
    if (e == 0) return intBitsToFloat(0x7f800000 | (u & ~0x7fffffff));
    return intBitsToFloat(u < 0 || (e == 255 && m != 0) ? 0x7fc00000 : e == 255 ? 0 : r);
}
float md_fixPower(float v) {
    int u = md_bits(v);
    if ((u & 0x7fffffff) > 0x7f800000) return v;
    int t = int(min(abs(v), 255.) * 8388608.);
    int y = u < 0 ? -t - ((t & 0x7fffff) != 0 ? 1 : 0) : t, i = y >> 23;
    int r = clamp(i + 127, -1, 255) * 0x800000 + (md_curve(256 + (y >> 17 & 63), y & 0x1ffff).x - 0x800000);
    return intBitsToFloat(i > 127 ? 0x7f800000 : r < 0x800000 ? 0 : r);
}
float md_fixLog(float v) {
    int u = md_bits(v), e = u >> 23 & 255, m = u & 0x7fffff;
    if (e == 0) return intBitsToFloat(~0x7fffff);
    if (u < 0 || (e == 255 && m != 0)) return intBitsToFloat(0x7fc00000);
    if (e == 255) return v;
    if (u == 0x3f800000) return 0.;
    ivec2 c = md_curve(320 + (m >> 17), m & 0x1ffff);
    int high = (e - 127) * 0x800000 + c.x, low = c.y;
    bool negative = high < 0;
    if (negative) { high = ~high + (low == 0 ? 1 : 0); low = -low & 0x1ffff; }
    float r = md_cut(high, low >> 4, 13) * 1.1920928955078125e-7;
    return negative ? -r : r;
}
// ahead: 1 for the cosine, a quarter of a turn.
float md_fixSine(float v, int ahead) {
    int u = md_bits(v), e = u >> 23 & 255, m = u & 0x7fffff | 0x800000;
    if (e == 255) return intBitsToFloat(0x7fc00000);
    // The mantissa times 0.15915494 (10680707 / 2^26), in two parts of 24 bits.
    int mh = m >> 12, ml = m & 4095, low = ml * 2435, middle = mh * 2435 + ml * 2607 + (low >> 12);
    int high = mh * 2607 + (middle >> 12);
    int turn = 0, left = e - 127;
    if (high < 0x800000) { high = high << 1 | (middle >> 11 & 1); --left; }
    if (e != 0) turn = left >= 25 ? 0 : left >= 0 ? high << left : left < -31 ? 0 : high >> -left;
    int quarter = (turn >> 23) + ahead, f = (turn ^ -(quarter & 1)) & 0x7fffff;
    ivec2 c = md_curve(384 + (f >> 17), f & 0x1ffff);
    float r = f == 0 ? 0. : c.x >= 0x1000000 ? 1. : md_cut(c.x, c.y >> 4, 13) * 5.9604644775390625e-8;
    int sign = quarter >> 1 & 1 ^ (ahead == 0 ? u >> 31 & 1 : 0);
    return intBitsToFloat(floatBitsToInt(r) | sign << 31);
}
#define MD_EACH(name, one) \
    float name(float x) { return one(x); } \
    vec2 name(vec2 x) { return vec2(one(x.x), one(x.y)); } \
    vec3 name(vec3 x) { return vec3(one(x.x), one(x.y), one(x.z)); } \
    vec4 name(vec4 x) { return vec4(one(x.x), one(x.y), one(x.z), one(x.w)); }
#define MD_SINE(x) md_fixSine(x, 0)
#define MD_COSINE(x) md_fixSine(x, 1)
MD_EACH(md_ownInverse, md_fixInverse)
MD_EACH(md_ownRoot, md_fixRoot)
MD_EACH(md_ownPower, md_fixPower)
MD_EACH(md_ownLog, md_fixLog)
MD_EACH(md_ownSine, MD_SINE)
MD_EACH(md_ownCosine, MD_COSINE)
#define MD_RCP(x) md_ownInverse(x)
#define inversesqrt(x) md_ownRoot(x)
#define exp2(x) md_ownPower(x)
#define log2(x) md_ownLog(x)
#define sin(x) md_ownSine(x)
#define cos(x) md_ownCosine(x)
#define exp(x) md_ownPower((x) * 1.44269502)
#define log(x) (md_ownLog(x) * 0.693147182)
#define pow(x, y) md_ownPower((y) * md_ownLog(x))
#define sqrt(x) md_ownInverse(md_ownRoot(x))
)";

/// The filter of a texture with one level. `repeats` is 1 for a texture that repeats.
inline constexpr char filters[] = R"(
// The sum of the four texels around a corner of texels. `w`: the shares of the one at the left bottom, right bottom, right top and
// left top, with the first row at the top.
#if __VERSION__ >= 310
vec4 md_four(sampler2D image, vec2 at, vec4 w, bool repeats) {
    return vec4(dot(w, textureGather(image, at, 0)), dot(w, textureGather(image, at, 1)), dot(w, textureGather(image, at, 2)),
                dot(w, textureGather(image, at, 3)));
}
#else
vec4 md_four(sampler2D image, vec2 at, vec4 w, bool repeats) {
    ivec2 n = textureSize(image, 0), high = ivec2(at * vec2(n) + .5), low = high - 1;
    if (repeats) {
        low += n * ivec2(lessThan(low, ivec2(0)));
        high -= n * ivec2(greaterThanEqual(high, n));
    } else {
        low = max(low, 0);
        high = min(high, n - 1);
    }
    return texelFetch(image, ivec2(low.x, high.y), 0) * w.x + texelFetch(image, high, 0) * w.y
         + texelFetch(image, ivec2(high.x, low.y), 0) * w.z + texelFetch(image, low, 0) * w.w;
}
#endif
// The place in 2^-21 of the picture.
ivec2 md_steps(vec2 uv, bool repeats) {
    // Infinity repeats as 0, and what is not a number is 0. Its comparisons are false.
    uv = repeats ? mix(vec2(0.), uv, lessThan(abs(uv), vec2(1e9))) : mix(vec2(0.), min(uv, 1.), greaterThan(uv, vec2(0.)));
    vec2 x = floor(uv * 2097152.);
    return ivec2(repeats ? x - floor(x * 4.76837158203125e-7) * 2097152. : x);
}
vec4 md_linear(sampler2D image, vec2 uv, bool repeats) {
    ivec2 n = textureSize(image, 0), x = md_steps(uv, repeats);
    ivec2 k = (((x >> 10) * n + (((x & 1023) * n + 4096) >> 10)) >> 3) - 128, f = k & 255;
    int both = (f.x * f.y + 128) >> 8;
    vec4 w = vec4(f.y - both, both, f.x - both, 256 - f.x - f.y + both);
    vec2 at = vec2((k >> 8) + 1) / vec2(n);
    if (!repeats) at = clamp(at, 0., 1.);
    vec4 s = floor(md_four(image, at, w, repeats) * 255. + .5);
    s += floor(s * .00390625 + .5);
    // s / 65535, rounded.
    MD_EXACT vec4 more = MD_JOIN(s, vec4(1.52590219e-5), s);
    return more * 1.52587890625e-5;
}
vec4 md_nearest(sampler2D image, vec2 uv, bool repeats) {
    ivec2 n = textureSize(image, 0), x = md_steps(uv, repeats);
    return texelFetch(image, min(((x >> 10) * n + (((x & 1023) * n) >> 10)) >> 11, n - 1), 0);
}
)";

/// The level of detail and the filter of textures with more than one level or with a depth. A slope in texels has 10 bits, and
/// the length of a slope is its larger part and 11/32 of the smaller one.
inline constexpr char levels[] = R"(
precision highp sampler3D;
// x * factor / 2^cut, rounded, in units of 2^cut / 512 of the power of x. x has 10 bits.
vec2 md_times(vec2 x, int factor, int cut) {
    ivec2 u = floatBitsToInt(x);
    return vec2(((u >> 14 & 511 | 512) * factor + (1 << (cut - 1))) >> cut) * intBitsToFloat(u & 0x7f800000);
}
vec2 md_ten(vec2 x) { return intBitsToFloat(floatBitsToInt(x) & ~0x3fff); }
// Of two slopes: (|du|, |dv|) of each.
vec2 md_lengths(vec2 a, vec2 b) {
    vec2 high = vec2(max(a.x, a.y), max(b.x, b.y)), low = vec2(min(a.x, a.y), min(b.x, b.y));
    return md_ten(high) + md_times(low, 11, 3) * .00048828125;
}
// The same, times 11/16.
vec2 md_joinedLengths(vec2 a, vec2 b) {
    vec2 high = vec2(max(a.x, a.y), max(b.x, b.y)), low = vec2(min(a.x, a.y), min(b.x, b.y));
    return md_ten(md_times(high, 11, 3) * .0009765625) + md_times(low, 121, 6) * .000244140625;
}
// A slope times the size, with the rows that the multiplier cuts.
vec2 md_texels(vec2 slope, ivec2 n) {
    ivec2 u = floatBitsToInt(abs(slope)), m = u >> 14 & 511 | 512, e = ivec2(md_msb(n.x), md_msb(n.y));
    ivec2 s = ivec2(e.x > 9 ? n.x >> (e.x - 9) : n.x << (9 - e.x), e.y > 9 ? n.y >> (e.y - 9) : n.y << (9 - e.y)), sum = m * s;
    if (((s.x | s.y) & 63) != 0)
        for (int i = 0; i < 6; ++i) sum -= (s >> i & 1) * (m << i & 63);
    vec2 r = vec2(((sum >> 6) + 7) >> 3) * intBitsToFloat((u & 0x7f800000) + ((e - 9) << 23));
    return mix(vec2(0.), md_ten(r), greaterThanEqual(u & 0x7f800000, ivec2(0xa000000)));
}
// The level in 1/256 of the slopes of a place.
int md_level(vec2 dx, vec2 dy, ivec2 n) {
    vec2 a = md_texels(dx, n), b = md_texels(dy, n), high = max(a, b), low = min(a, b);
    vec2 longest = md_lengths(a, b);
    // The sum and the difference of the slopes. The smaller one loses its bits below 2^-10 of the larger one.
    ivec2 power = floatBitsToInt(high) & 0x7f800000;
    low = floor(low * intBitsToFloat(0x44800000 + 0x3f800000 - power)) * intBitsToFloat(max(power - 0x5000000, 0));
    vec2 sum = high + low, rest = high - low;
    bvec2 same = greaterThanEqual((floatBitsToInt(dx) ^ floatBitsToInt(dy)), ivec2(0));
    vec2 joined = same.x == same.y ? md_joinedLengths(sum, rest) : md_joinedLengths(vec2(sum.x, rest.y), vec2(rest.x, sum.y));
    int r = floatBitsToInt(max(max(longest.x, longest.y), max(joined.x, joined.y))), k = r >> 15 & 255;
    return ((r >> 23) - 127) * 256 + texelFetch(md_curves, ivec2(k >> 2, 7), 0)[k & 3];
}
// a - b as the GPU takes it for a slope. The smaller one is rounded to the last place of the larger one, but exactly half a place
// stays: numbers on both sides of a power of 2 have an exact difference. With different signs it is cut there.
// The signs come from the bits: the compiler of Direct3D 11 loses the one of `ivec2(sign(a))` here.
vec2 md_less(vec2 a, vec2 b) {
    ivec2 signA = floatBitsToInt(a) >> 31 | 1, signB = floatBitsToInt(b) >> 31 | 1;
    ivec2 e = clamp(max(floatBitsToInt(abs(a)), floatBitsToInt(abs(b))) >> 23, 30, 254);
    vec2 up = intBitsToFloat((277 - e) << 23), sizeA = abs(a) * up, sizeB = abs(b) * up, partA = fract(sizeA), partB = fract(sizeB);
    // In halves of that place.
    ivec2 same = ivec2(equal(signA, signB)) | ivec2(equal(a, vec2(0.))) | ivec2(equal(b, vec2(0.)));
    ivec2 x = 2 * ivec2(sizeA) + same * (ivec2(greaterThanEqual(partA, vec2(.5))) + ivec2(greaterThan(partA, vec2(.5))));
    ivec2 y = 2 * ivec2(sizeB) + same * (ivec2(greaterThanEqual(partB, vec2(.5))) + ivec2(greaterThan(partB, vec2(.5))));
    ivec2 d = x * signA - y * signB, size = abs(d);
    return vec2(sign(d) * (size & ~(size >> 24))) * intBitsToFloat((e - 24) << 23);
}
// The GPU takes the slopes of the first row and of the first column of a block of 2x2 pixels. `dFdx` can give those, or the ones of
// the own row. The bits of the three places come from it as whole numbers, because a difference that it rounds can give another level.
// A place from 2^97 on in one of these pixels takes the last level. What is not a number counts as 0.
int md_levelOf(vec2 uv, ivec2 n) {
    uv = mix(uv, vec2(0.), greaterThan(floatBitsToInt(uv) & 0x7fffffff, ivec2(0x7f800000)));
    ivec2 u = md_bits(uv);
    vec2 at = vec2(ivec2(gl_FragCoord.xy) & 1);
    vec4 v = vec4(u >> 12, u & 4095), one, right, below;
    float own = dFdx(at.x * at.y) * at.y;
    if (own + abs(dFdy(own)) > 0.) {
        vec4 x = dFdx(v), left = v - at.x * x, y = dFdy(left);
        right = left + x;
        one = left - at.y * y;
        below = one + y;
        right -= at.y * dFdy(right);
    } else {
        one = dFdx(v * (at.x - 1.));
        right = dFdx(v * at.x);
        below = dFdy(v * at.y);
    }
    ivec4 a = ivec4(one), b = ivec4(right), c = ivec4(below);
    vec2 first = intBitsToFloat(a.xy << 12 | a.zw), second = intBitsToFloat(b.xy << 12 | b.zw), third = intBitsToFloat(c.xy << 12 | c.zw);
    vec2 far = max(max(abs(first), abs(second)), abs(third));
    if (max(far.x, far.y) >= 1.5845632502852868e29) return 32 << 8;
    return md_level(md_less(second, first), md_less(third, first), n);
}
// The first texel and the part of the next one in 1/256, for a size.
ivec4 md_texel(vec2 uv, ivec2 n, bool repeats) {
    ivec2 x = md_steps(uv, repeats), k = (((x >> 10) * n + (((x & 1023) * n + 4096) >> 10)) >> 3) - 128;
    if (!repeats) k = clamp(k, ivec2(0), (n - 1) << 8);
    return ivec4(k >> 8, k & 255);
}
int md_wrap(int x, int n) { return x < 0 ? x + n : x >= n ? x - n : x; }
ivec4 md_corners(ivec4 k, ivec2 n, bool repeats) {
    ivec4 c = ivec4(k.xy, k.xy + 1);
    return repeats ? ivec4(md_wrap(c.x, n.x), md_wrap(c.y, n.y), md_wrap(c.z, n.x), md_wrap(c.w, n.y)) : min(c, (n - 1).xyxy);
}
// `total` of 256, first between the columns, then between the rows.
vec4 md_weights(int total, ivec2 f) {
    int x = (total * f.x + 128) >> 8, both = (x * f.y + 128) >> 8, none = ((total - x) * (256 - f.y) + 128) >> 8;
    return vec4(none, x - both, total - x - none, both);
}
// A sum of bytes times weights, in 1/255 and 1/256, as a color.
vec4 md_whole(vec4 sum) {
    vec4 s = floor(sum * 255. + .5);
    s += floor(s * .00390625 + .5);
    MD_EXACT vec4 more = MD_JOIN(s, vec4(1.52590219e-5), s);
    return more * 1.52587890625e-5;
}
vec4 md_part(sampler2D image, vec2 uv, bool repeats, int level, int total) {
    ivec2 n = textureSize(image, level);
    ivec4 k = md_texel(uv, n, repeats), c = md_corners(k, n, repeats);
    vec4 w = md_weights(total, k.zw);
    return texelFetch(image, c.xy, level) * w.x + texelFetch(image, c.zy, level) * w.y + texelFetch(image, c.xw, level) * w.z
         + texelFetch(image, c.zw, level) * w.w;
}
int md_last(ivec2 n) { return md_msb(max(n.x, n.y)); }
vec4 md_linear(sampler2D image, vec2 uv, bool repeats, int level) {
    if (level <= 0) return md_linear(image, uv, repeats);
    int last = md_last(textureSize(image, 0));
    level = min(level, last << 8);
    vec4 sum = md_part(image, uv, repeats, level >> 8, 256 - (level & 255));
    if ((level & 255) != 0) sum += md_part(image, uv, repeats, (level >> 8) + 1, level & 255);
    return md_whole(sum);
}
vec4 md_nearest(sampler2D image, vec2 uv, bool repeats, int level) {
    level = clamp((level + 128) >> 8, 0, md_last(textureSize(image, 0)));
    ivec2 n = textureSize(image, level), x = md_steps(uv, repeats);
    return texelFetch(image, min(((x >> 10) * n + (((x & 1023) * n) >> 10)) >> 11, n - 1), level);
}
// Volumes have one level. They divide the weight between two pictures first.
vec4 md_linear(sampler3D image, vec3 uv, bool repeats) {
    ivec3 n = textureSize(image, 0);
    ivec4 k = md_texel(uv.xy, n.xy, repeats), c = md_corners(k, n.xy, repeats), d = md_texel(uv.zz, n.zz, repeats), z = md_corners(d, n.zz, repeats);
    vec4 sum = vec4(0.);
    for (int i = 0; i < 2; ++i) {
        vec4 w = md_weights(i == 0 ? 256 - d.z : d.z, k.zw);
        int at = i == 0 ? z.x : z.z;
        sum += texelFetch(image, ivec3(c.xy, at), 0) * w.x + texelFetch(image, ivec3(c.zy, at), 0) * w.y
             + texelFetch(image, ivec3(c.xw, at), 0) * w.z + texelFetch(image, ivec3(c.zw, at), 0) * w.w;
    }
    return md_whole(sum);
}
vec4 md_nearest(sampler3D image, vec3 uv, bool repeats) {
    ivec3 n = textureSize(image, 0);
    ivec4 x = ivec4(md_steps(uv.xy, repeats), md_steps(uv.zz, repeats)), m = n.xyzz;
    ivec4 k = min(((x >> 10) * m + (((x & 1023) * m) >> 10)) >> 11, m - 1);
    return texelFetch(image, k.xyz, 0);
}
)";

/// The values between the vertices, from `PackedPlane`. Each triangle has 8 texels for up to 6 values: their first four words, then the last ones.
inline constexpr char planes[] = R"(
flat in highp int md_triangle;
uniform highp isampler2D md_moving, md_still;
float md_scaled(int high, int low, int rest) {
    bool below = high < 0;
    if (below) { high = ~high; low = 4095 - low; }
    int unit = (rest >> 23 & 511) - 256 + 12, first = unit >> 1;
    float r = md_cut(high, low, 12) * intBitsToFloat((first + 127) << 23) * intBitsToFloat((unit - first + 127) << 23);
    return below ? -r : r;
}
// A slope of a wide plane times a distance, rounded down: x * 4096 + y last places.
ivec2 md_times(int slope, int far) {
    int move = (slope >> 24 & 63) - 36, m = slope & 0xffffff;
    if (slope < 0) far = -far;
    int low = (m & 4095) * far, high = (m >> 12) * far + (low >> 12);
    low &= 4095;
    if (move >= 0) return ivec2(high << move | low >> (12 - move), low << move & 4095);
    if (move > -12) return ivec2(high >> -move, (high & ((1 << -move) - 1)) << (12 + move) | low >> -move);
    high >>= -move - 12;
    return ivec2(high >> 12, high & 4095);
}
// Half a slope, cut to 8 last places, toward the pixel in its quad.
int md_half(int slope, int at) {
    int move = (slope >> 24 & 63) - 36, m = slope & 0xffffff;
    int size = (move >= 0 ? m << move : m >> min(-move, 24)) >> 4 << 3;
    return (slope < 0) == ((at & 1) != 0) ? -size : size;
}
float md_wide(ivec4 p, int rest) {
    ivec2 at = ivec2(gl_FragCoord.xy), from = (at | 1) - (ivec2(p.w, p.w >> 16) & 65535);
    ivec2 a = md_times(p.x, from.x), b = md_times(p.y, from.y);
    int part = md_half(p.x, at.x) + md_half(p.y, at.y);
    int low = (p.z & 4095) + a.y + b.y + (part & 4095);
    int high = ((rest & 4095) << 20 | (p.z >> 12 & 0xfffff)) + a.x + b.x + (part >> 12) + (low >> 12);
    return md_scaled(high, low & 4095, rest);
}
float md_value(ivec4 p, int rest) {
    if ((rest >> 22 & 1) != 0) return intBitsToFloat(p.z);
    if ((rest >> 21 & 1) != 0) return md_wide(p, rest);
    ivec2 at = ivec2(gl_FragCoord.xy), even = at & ~1;
    int more = rest & 0xfffff;
    ivec2 slope = p.xy, own = (rest >> 20 & 1) != 0 ? ivec2(0, more) : ivec2(more, 0);
    // The halves are cut to 16 steps, toward zero.
    ivec2 negative = slope >> 31;
    ivec2 part = ((slope + (negative & (15 + ivec2(notEqual(own, ivec2(0)))))) & ~15) * (at & 1);
    uint fraction = (uint(p.z) & 0xfffffu) + uint(own.x) * uint(even.x) + uint(own.y) * uint(even.y);
    ivec2 lows = (slope & 4095) * even + (part & 4095);
    ivec2 highs = (slope >> 12) * even + (part >> 12);
    int low = (p.z >> 20 & 4095) + int(fraction >> 20) + lows.x + lows.y;
    int high = p.w + highs.x + highs.y + (low >> 12);
    return md_scaled(high, low & 4095, rest);
}
ivec4 md_words(highp isampler2D image, int i) { return texelFetch(image, ivec2((md_triangle & 255) * 8 + i, md_triangle >> 8), 0); }
vec2 md_pair(highp isampler2D image, int i) {
    ivec4 last = md_words(image, 6);
    return vec2(md_value(md_words(image, i), last[i]), md_value(md_words(image, i + 1), last[i + 1]));
}
vec4 md_color() {
    ivec4 a = md_words(md_moving, 6), b = md_words(md_moving, 7);
    return vec4(md_value(md_words(md_moving, 2), a.z), md_value(md_words(md_moving, 3), a.w),
                md_value(md_words(md_moving, 4), b.x), md_value(md_words(md_moving, 5), b.y));
}
uniform highp isampler2D md_hues;
vec3 md_hue(int i) {
    int block = i >> 1, first = (i & 1) * 3;
    ivec2 at = ivec2((md_triangle & 127) * 16 + block * 8, md_triangle >> 7);
    ivec4 a = texelFetch(md_hues, at + ivec2(6, 0), 0), b = texelFetch(md_hues, at + ivec2(7, 0), 0);
    int rest[6] = int[6](a.x, a.y, a.z, a.w, b.x, b.y);
    vec3 r;
    for (int k = 0; k < 3; ++k) r[k] = md_value(texelFetch(md_hues, at + ivec2(first + k, 0), 0), rest[first + k]);
    return r;
}
#define vUV md_pair(md_moving, 0)
#define vColor md_color()
#define vOriginal md_pair(md_still, 0)
#define vPolar md_pair(md_still, 2)
)";
inline constexpr char planesVS[] = R"(
layout(location=0) in vec2 position;
flat out highp int md_triangle;
void main() {
    gl_Position = vec4(placed(vec2(position.x, -position.y)), 0., 1.);
    md_triangle = gl_VertexID / 3;
})";

/// How the reference GPU blends 8 bits. `last` is the color in the target, and its alpha stays. With `md_rest` the alpha of the
/// new color is the share of the last one.
inline constexpr char blending[] = R"(
uniform bool md_rest;
vec4 md_blend(vec4 c, vec4 last, bool additive) {
    vec4 s = floor(floor(clamp(c, 0., 1.) * 4096.) * (255. / 4096.) + .4999);
    if (md_rest) s.a = 255. - s.a;
    vec3 d = floor(last.rgb * 255. + .5);
    vec3 sum = floor((s.rgb * s.a + d * (additive ? 255. : 255. - s.a) + 127.5) * .00392156862745098);
    return vec4((min(sum, 255.) + .25) / 255., last.a);
}
)";
/// How a shader reads its target.
enum class Fetch { none, arm, ext };
inline Fetch fetch() {
    static const Fetch kind = [] {
        const std::string all = std::string(" ") + reinterpret_cast<const char*>(glGetString(GL_EXTENSIONS)) + " ";
        if (all.find(" GL_ARM_shader_framebuffer_fetch ") != std::string::npos) return Fetch::arm;
        return all.find(" GL_EXT_shader_framebuffer_fetch ") != std::string::npos ? Fetch::ext : Fetch::none;
    }();
    return kind;
}

inline void replaceAll(std::string& text, const std::string& old, const std::string& next) {
    for (size_t at = 0; (at = text.find(old, at)) != std::string::npos; at += next.size()) text.replace(at, old.size(), next);
}
/// The reads of images with one level get `md_linear` or `md_nearest`. Others keep the filter of the GPU.
/// Every read of a texture becomes a call of `md_texN_mode_at`, which filters as the reference GPU does.
inline void ownFilters(std::string& text) {
    for (const std::string kind : {"2D", "3D"}) {
        const std::string key = "uniform highp sampler" + kind + " md_tex", place = kind == "2D" ? "vec2" : "vec3";
        for (size_t at = 0; (at = text.find(key, at)) != std::string::npos; at += key.size()) {
            const size_t begin = at + key.size() - 6, end = text.find(';', begin);
            const std::string name = text.substr(begin, end - begin);  // md_tex0_fw
            const std::string mode = name.substr(name.find('_', 6) + 1);
            const bool repeats = mode == "fw" || mode == "pw";
            const std::string wraps = mode == "smain" ? "md_repeats" : repeats ? "true" : "false";
            const std::string filter = std::string(mode[0] == 'p' ? "md_nearest(" : "md_linear(") + name + ", uv, " + wraps;
            for (const char* read : {"texture(", "textureGrad("}) replaceAll(text, read + name + ", ", name + "_at(");
            replaceAll(text, "textureLod(" + name + ", ", name + "_lod(");
            const auto add = [&](const std::string& more, const std::string& level, const char* call = "_at(") {
                text.insert(end + 1, "\nvec4 " + name + call + place + " uv" + more + ") { return " + filter + level + "); }");
            };
            // The pictures of the feedback and the volumes have one level, so the level, a bias and the slopes have no effect.
            const bool one = kind == "3D" || std::atoi(name.c_str() + 6) < 4;
            const std::string size = "textureSize(" + name + ", 0)";
            add(", " + place + " dx, " + place + " dy", one ? "" : ", md_level(dx, dy, " + size + ")");
            add(", float level", one ? "" : ", int(floor(clamp(level, -1., 32.) * 256.))", "_lod(");
            add(", float bias", one ? "" : ", md_levelOf(uv, " + size + ") + int(bias * 256.)");
            add("", one ? "" : ", md_levelOf(uv, " + size + ")");
        }
    }
}
/// The text of a shader with everything above. `result` is its output, and `additive` tells how to blend it.
inline std::string withFixed(std::string text, const std::string& result, const char* additive) {
    std::string head;
    if (fetch() != Fetch::none) {
        head = fetch() == Fetch::arm ? "#extension GL_ARM_shader_framebuffer_fetch : require\n" : "#extension GL_EXT_shader_framebuffer_fetch : require\n";
        const std::string last = fetch() == Fetch::arm ? "gl_LastFragColorARM" : result;
        if (fetch() == Fetch::ext) replaceAll(text, "out vec4 " + result + ";", "inout vec4 " + result + ";");
        replaceAll(text, "void main()", "void md_main()");
        text += std::string(blending) + "void main() {\n    vec4 last = " + last + ";\n    md_main();\n    " + result + " = md_blend(" + result + ", last, " + additive + ");\n}\n";
    }
    return "#version 300 es\n" + head + functions + "uniform bool md_repeats;\n" + filters + levels + planes + text;
}
/// `MD_KEEP` around the results of the original's code, which has one operation in a line. A driver for Vulkan takes 0 for
/// `log2(0.) * 1.5` where it sees both.
inline void keep(std::string& text) {
    size_t at = text.find("// original code"), end;
    if (at == std::string::npos) return;
    const size_t last = text.find("ret = oC0", at);
    std::string made = text.substr(0, at);
    for (; at < std::min(last, text.size()); at = end + 1) {
        end = std::min(text.find('\n', at), text.size() - 1);
        const std::string line = text.substr(at, end - at);
        const size_t is = line.find(" = ");
        const std::string value = is == std::string::npos ? "" : line.substr(is + 3);
        // Not the numbers, the names of two values, the copies and the pictures.
        const bool counts = value.size() > 1 && value.back() == ';' && line.find("const ") == std::string::npos && line.find("b = ") == std::string::npos
            && value.find_first_of("(+*-") != std::string::npos && value.find("texture") == std::string::npos && value.compare(0, 6, "float4") && value.compare(0, 4, "int(");
        made += (counts ? line.substr(0, is + 3) + "MD_KEEP(" + value.substr(0, value.size() - 1) + ");" : line) + "\n";
    }
    text = made + text.substr(at);
}
/// A generated shader with the reference GPU's functions, filter, blending and values between the vertices.
inline std::string shader(const char* source) {
    std::string text = source;
    text.erase(0, text.find('\n') + 1);
    keep(text);
    ownFilters(text);
    for (const char* input : {"in vec2 vUV;", "in vec2 vOriginal;", "in vec4 vColor;", "in vec2 vPolar;"}) replaceAll(text, input, "");
    for (int i = 0; i < 4; ++i) {
        const std::string name = std::string("v_hue_") + char('a' + i);
        replaceAll(text, "in vec3 " + name + ";", "#define " + name + " md_hue(" + std::to_string(i) + ")");
    }
    return withFixed(text, "resultColor", "false");
}
/// The shader of the blur in GLES.hpp.
inline std::string blur(const char* source) {
    std::string text = source;
    text.erase(0, text.find('\n') + 1);
    replaceAll(text, "in vec2 uv;", "");
    replaceAll(text, "void main() {", "void main() {\n    vec2 uv = md_pair(md_moving, 0);");
    replaceAll(text, "textureLod(source, a, 0.)", "md_linear(source, a, false)");
    replaceAll(text, "textureLod(source, b, 0.)", "md_linear(source, b, false)");
    replaceAll(text, "1. / inversesqrt(", "MD_RCP(inversesqrt(");
    replaceAll(text, "min(uv.y, uv.x))));", "min(uv.y, uv.x)))));");
    return std::string("#version 300 es\n") + functions + filters + planes + text;
}
inline constexpr char cornersVS[] = R"(#version 300 es
layout(location=0) in vec2 position;
flat out highp int md_triangle;
void main() {
    gl_Position = vec4(position, 0., 1.);
    md_triangle = gl_VertexID / 3;
})";
/// The pixels of lines, as points: the places in the picture and the number of the planes.
inline constexpr char linesVS[] = R"(#version 300 es
precision highp float;
layout(location=0) in ivec3 pixel;
uniform vec2 center;
flat out highp int md_triangle;
out vec4 lineColor;
out vec2 lineUV;
void main() {
    md_triangle = pixel.z;
    lineColor = vec4(0.);
    lineUV = vec2(0.);
    gl_Position = vec4((vec2(pixel.xy) + .5) / center - 1., 0., 1.);
    gl_PointSize = 1.;
})";
/// The shapes, borders, lines and points. All values of a point are the same, so it needs no planes.
inline std::string geometry() {
    return withFixed(R"(
uniform highp sampler2D image;
uniform bool textured, md_flat, md_additive;
in vec4 lineColor;
in vec2 lineUV;
layout(location = 0) out vec4 outputColor;
void main() {
    vec4 c = md_flat ? md_color() : lineColor;
    if (textured) c *= md_linear(image, md_flat ? md_pair(md_moving, 0) : lineUV, md_repeats);
    outputColor = clamp(c, 0., 1.);
}
)", "outputColor", "md_additive");
}

/// The place of a vertex as `placeVS` in GLES.hpp calculates it, in 1/256 pixel. Each step rounds.
inline double linePlace(float p, float center) {
    const volatile float product = p * center;
    const volatile float sum = product + center;
    const volatile float pixel = sum + .5f;
    return std::nearbyint(pixel * 256.);
}
/// The same for a triangle. Up to 2^29 its determinant fits in 64 bits.
inline int64_t placed(float p, float center) { return int64_t(std::clamp(linePlace(p, center), -0x1p29, 0x1p29)); }
/// The planes of a list of triangles in a texture, 8 texels for up to 6 values of a triangle.
struct Planes {
    static constexpr int block = 8, rowBlocks = 256;
    GLuint image = 0;
    int rows = 0;
    std::vector<int32_t> words;
    Planes() = default;
    Planes(const Planes&) = delete;
    Planes& operator=(const Planes&) = delete;
    ~Planes() { if (image) glDeleteTextures(1, &image); }
    void resize(int blocks) { words.resize(size_t((blocks + rowBlocks - 1) / rowBlocks) * rowBlocks * block * 4); }
    /// Value `i` of a block, from the values of the vertices of a triangle or of a line.
    template<class Shape, class... Values> void set(int at, int i, const Shape& shape, Values... values) {
        int32_t* out = words.data() + size_t(at) * block * 4;
        gpu::PackedPlane p{};
        const float v[] = {values...};
        if (!(std::isfinite(values) && ...)) {
            p.words[2] = 0x7fc00000;
            p.words[4] = 1u << 22;
        } else if (((values == v[0]) && ...)) {
            // The slopes are 0.
            std::memcpy(&p.words[2], v, 4);
            p.words[4] = 1u << 22;
        } else {
            p = gpu::pack(shape, gpu::plane(shape, v));
        }
        std::memcpy(out + i * 4, p.words, 16);
        std::memcpy(out + 24 + i, &p.words[4], 4);
    }
    void upload() {
        const int needed = int(words.size() / (rowBlocks * block * 4));
        glActiveTexture(GL_TEXTURE0);
        if (needed > rows) {
            if (image) glDeleteTextures(1, &image);
            glGenTextures(1, &image);
            glBindTexture(GL_TEXTURE_2D, image);
            glTexStorage2D(GL_TEXTURE_2D, 1, GL_RGBA32I, rowBlocks * block, needed);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
            glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
            rows = needed;
        }
        glBindTexture(GL_TEXTURE_2D, image);
        glTexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, rowBlocks * block, needed, GL_RGBA_INTEGER, GL_INT, words.data());
        glBindTexture(GL_TEXTURE_2D, 0);
    }
    void bind(int unit) const {
        glActiveTexture(GL_TEXTURE0 + unit);
        glBindTexture(GL_TEXTURE_2D, image);
        glBindSampler(unit, 0);
    }
};
/// The triangles of a mesh of vertices with 12 floats (MD_MESH_STRIDE): place, uv, original uv, polar, color.
/// The pixels of all lines of a batch.
struct Lines {
    struct Pixel { int32_t x, y, planes; };
    GLuint array = 0, buffer = 0;
    std::vector<Pixel> pixels;
    Lines() = default;
    Lines(const Lines&) = delete;
    Lines& operator=(const Lines&) = delete;
    ~Lines() {
        if (array) glDeleteVertexArrays(1, &array);
        if (buffer) glDeleteBuffers(1, &buffer);
    }
    void upload() {
        if (!array) glGenVertexArrays(1, &array);
        if (!buffer) glGenBuffers(1, &buffer);
        glBindVertexArray(array);
        glBindBuffer(GL_ARRAY_BUFFER, buffer);
        glBufferData(GL_ARRAY_BUFFER, pixels.size() * sizeof(Pixel), pixels.data(), GL_STREAM_DRAW);
        glEnableVertexAttribArray(0);
        glVertexAttribIPointer(0, 3, GL_INT, sizeof(Pixel), nullptr);
    }
};
struct Mesh {
    static constexpr int stride = 12;
    std::vector<uint32_t> indices;
    std::vector<gpu::Triangle> triangles;
    std::vector<float> known, places;  // the values that seldom change, and the places of the corners
    Planes moving, still, hues;
    int width = 0, height = 0;
    GLuint array = 0, buffer = 0;
    ~Mesh() {
        if (array) glDeleteVertexArrays(1, &array);
        if (buffer) glDeleteBuffers(1, &buffer);
    }
    int count() const { return int(indices.size()); }
    void setIndices(const uint32_t* data, int n) {
        indices.assign(data, data + n);
        known.clear();
    }
    template<class Set> void each(const float* vertices, Set set) {
        for (size_t t = 0; t < triangles.size(); ++t)
            set(int(t), triangles[t], vertices + indices[3 * t] * stride, vertices + indices[3 * t + 1] * stride, vertices + indices[3 * t + 2] * stride);
    }
    void update(const float* vertices, int n, int w, int h, const float* corners) {
        bool same = known.size() == size_t(n) * 6 && w == width && h == height;
        for (int i = 0; i < n && same; ++i) {
            const float* v = vertices + i * stride;
            same = !std::memcmp(&known[i * 6], v, 8) && !std::memcmp(&known[i * 6 + 2], v + 4, 16);
        }
        if (!same) {
            known.resize(size_t(n) * 6);
            for (int i = 0; i < n; ++i) {
                std::memcpy(&known[i * 6], vertices + i * stride, 8);
                std::memcpy(&known[i * 6 + 2], vertices + i * stride + 4, 16);
            }
            width = w;
            height = h;
            triangles.resize(indices.size() / 3);
            places.resize(indices.size() * 2);
            for (size_t t = 0; t < triangles.size(); ++t) {
                std::array<gpu::Triangle::Place, 3> p;
                for (int k = 0; k < 3; ++k) {
                    const float* v = vertices + indices[3 * t + k] * stride;
                    places[6 * t + 2 * k] = v[0];
                    places[6 * t + 2 * k + 1] = v[1];
                    p[k] = {{placed(v[0], .5f * w), placed(-v[1], .5f * h)}};
                }
                triangles[t] = gpu::Triangle(p, w, h);
            }
            still.resize(int(triangles.size()));
            each(vertices, [this](int at, const gpu::Triangle& t, const float* a, const float* b, const float* c) {
                for (int i = 0; i < 4; ++i) still.set(at, i, t, a[4 + i], b[4 + i], c[4 + i]);
            });
            still.upload();
            if (!array) glGenVertexArrays(1, &array);
            if (!buffer) glGenBuffers(1, &buffer);
            glBindVertexArray(array);
            glBindBuffer(GL_ARRAY_BUFFER, buffer);
            glBufferData(GL_ARRAY_BUFFER, places.size() * sizeof(float), places.data(), GL_STATIC_DRAW);
            glEnableVertexAttribArray(0);
            glVertexAttribPointer(0, 2, GL_FLOAT, GL_FALSE, 8, nullptr);
        }
        moving.resize(int(triangles.size()));
        each(vertices, [this](int at, const gpu::Triangle& t, const float* a, const float* b, const float* c) {
            for (int i = 0; i < 2; ++i) moving.set(at, i, t, a[2 + i], b[2 + i], c[2 + i]);
            for (int i = 0; i < 4; ++i) moving.set(at, 2 + i, t, a[8 + i], b[8 + i], c[8 + i]);
        });
        moving.upload();
        if (!corners) return;
        // The colors of the corners, as `meshVS` in GLES.hpp gives them to the vertices.
        hues.resize(int(triangles.size()) * 2);
        each(vertices, [&](int at, const gpu::Triangle& t, const float* a, const float* b, const float* c) {
            const auto color = [corners](const float* v, int i, int channel) {
                const float low = std::min(v[2], v[3]), share[4] = {v[3] - low, low, 1.f - std::max(v[2], v[3]), v[2] - low};
                float sum = 0;
                for (int k = 0; k < 4; ++k) sum += share[k] * corners[(i * 4 + k) * 4 + channel];
                return sum;
            };
            for (int i = 0; i < 4; ++i) for (int k = 0; k < 3; ++k)
                hues.set(at * 2 + i / 2, i % 2 * 3 + k, t, color(a, i, k), color(b, i, k), color(c, i, k));
        });
        hues.upload();
    }
};

/// A rectangle with one pair of values, for the blur: the corners are (0, 0), (1, 0), (0, 1) and (1, 1).
struct Quad {
    Planes planes;
    GLuint array = 0, buffer = 0;
    ~Quad() {
        if (array) glDeleteVertexArrays(1, &array);
        if (buffer) glDeleteBuffers(1, &buffer);
    }
    void update(int width, int height, float moveX, float moveY) {
        static constexpr int order[6] = {0, 1, 2, 1, 2, 3};
        float places[12];
        gpu::Triangle::Place corners[6];
        for (int i = 0; i < 6; ++i) {
            const float x = float(order[i] & 1) * 2 - 1 + moveX, y = 1 - float(order[i] >> 1) * 2 + moveY;
            places[2 * i] = x;
            places[2 * i + 1] = y;
            corners[i] = {{int64_t(std::nearbyint((x * .5 + .5) * width * 256)), int64_t(std::nearbyint((y * .5 + .5) * height * 256))}};
        }
        planes.resize(2);
        for (int t = 0; t < 2; ++t) {
            const gpu::Triangle triangle({corners[3 * t], corners[3 * t + 1], corners[3 * t + 2]}, width, height);
            const int* o = order + 3 * t;
            planes.set(t, 0, triangle, float(o[0] & 1), float(o[1] & 1), float(o[2] & 1));
            planes.set(t, 1, triangle, float(o[0] >> 1), float(o[1] >> 1), float(o[2] >> 1));
        }
        planes.upload();
        if (!array) glGenVertexArrays(1, &array);
        if (!buffer) glGenBuffers(1, &buffer);
        glBindVertexArray(array);
        glBindBuffer(GL_ARRAY_BUFFER, buffer);
        glBufferData(GL_ARRAY_BUFFER, sizeof places, places, GL_STREAM_DRAW);
        glEnableVertexAttribArray(0);
        glVertexAttribPointer(0, 2, GL_FLOAT, GL_FALSE, 8, nullptr);
    }
};

/// The tables of the functions.
struct Tables {
    GLuint curveImage = 0, squareImage = 0;
    void initialize() {
        std::vector<int32_t> rows(512 * 4);
        for (int i = 0; i < gpu::curveCount; ++i) {
            const auto& c = gpu::curves[i];
            const int32_t row[4] = {int32_t(c.c0 >> 17), int32_t(c.c0 & 0x1ffff), c.c1, c.c2 * 4};
            std::copy(row, row + 4, rows.begin() + i * 4);
        }
        // The last row has the steps of the level of detail.
        std::copy_n(gpu::levelSteps, 256, rows.begin() + 448 * 4);
        curveImage = image(GL_RGBA32I, 64, 8, GL_RGBA_INTEGER, GL_INT, rows.data());
        // The square of 17 bits without the products of two bits below 2^19, in 2^19.
        std::vector<uint16_t> squares(1 << 17);
        for (uint32_t x = 0; x < squares.size(); ++x) {
            uint64_t sum = 0;
            for (int j = 10; j <= 16; ++j)
                if (x >> j & 1) sum += (uint64_t(x & ((1u << j) - 1) & ~((1u << (18 - j)) - 1)) << (j + 1)) + (uint64_t(1) << (2 * j));
            squares[x] = uint16_t(sum >> 19);
        }
        glPixelStorei(GL_UNPACK_ALIGNMENT, 2);
        squareImage = image(GL_R16UI, 512, 256, GL_RED_INTEGER, GL_UNSIGNED_SHORT, squares.data());
        glPixelStorei(GL_UNPACK_ALIGNMENT, 4);
    }
    void bind(int unit) const {
        const GLuint images[] = {curveImage, squareImage};
        for (int i = 0; i < 2; ++i) {
            glActiveTexture(GL_TEXTURE0 + unit + i);
            glBindTexture(GL_TEXTURE_2D, images[i]);
            glBindSampler(unit + i, 0);
        }
    }
    static GLuint image(GLenum kind, int w, int h, GLenum format, GLenum type, const void* data) {
        GLuint id = 0;
        glGenTextures(1, &id);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, id);
        glTexStorage2D(GL_TEXTURE_2D, 1, kind, w, h);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_NEAREST);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_NEAREST);
        if (data) glTexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, w, h, format, type, data);
        glBindTexture(GL_TEXTURE_2D, 0);
        return id;
    }
    ~Tables() {
        if (curveImage) glDeleteTextures(1, &curveImage);
        if (squareImage) glDeleteTextures(1, &squareImage);
    }
};
}
