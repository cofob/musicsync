// The shader text of GLESFixed.hpp against the GPU. On the reference GPU (NVIDIA) both must give the same bits. On other GPUs
// the hashes of the own results must be those of the reference GPU: they are printed for a comparison.
#ifdef _WIN32
#include <string>
#include "WindowsGLES.hpp"
using milk::windows::Context;
#else
#include <EGL/egl.h>
#endif
#include "GLES.hpp"
#include "GLESFixed.hpp"
#include <fstream>
#include <iostream>
#include <random>

namespace {
#ifndef _WIN32
struct Context {
    Context(int width, int height) {
        auto display = eglGetDisplay(EGL_DEFAULT_DISPLAY);
        EGLConfig config;
        EGLint count;
        const EGLint attr[] = {EGL_SURFACE_TYPE,EGL_PBUFFER_BIT,EGL_RENDERABLE_TYPE,EGL_OPENGL_ES3_BIT,EGL_NONE};
        const EGLint size[] = {EGL_WIDTH,width,EGL_HEIGHT,height,EGL_NONE};
        const EGLint version[] = {EGL_CONTEXT_CLIENT_VERSION,3,EGL_NONE};
        if (!eglInitialize(display,nullptr,nullptr) || !eglChooseConfig(display,attr,&config,1,&count) || !count)
            throw std::runtime_error("Cannot initialize EGL");
        auto surface = eglCreatePbufferSurface(display,config,size);
        if (!eglMakeCurrent(display,surface,surface,eglCreateContext(display,config,EGL_NO_CONTEXT,version)))
            throw std::runtime_error("Cannot make GLES context current");
    }
};
#endif
constexpr int side = 1024;
constexpr char vertex[] = "#version 300 es\nvoid main() { gl_Position = vec4(gl_VertexID == 1 ? 3. : -1., gl_VertexID == 2 ? 3. : -1., 0., 1.); }";
// Half of the numbers are random bits, and half have a usual size.
constexpr char numbers[] = R"(
layout(location = 0) out highp uvec4 result;
uint mixed(uint x) { x ^= x >> 16; x *= 0x7feb352du; x ^= x >> 15; x *= 0x846ca68bu; return x ^ x >> 16; }
uint random(uint salt) { return mixed(uint(gl_FragCoord.y) * 1024u + uint(gl_FragCoord.x) + salt * 0x100000u); }
float number() {
    uint u = random(1u);
    if ((random(2u) & 1u) == 0u) u = u & 0x807fffffu | (100u + (random(3u) % 50u)) << 23;
    return uintBitsToFloat(u);
}
uint bits(float x) { uint u = floatBitsToUint(x); return (u & 0x7fffffffu) > 0x7f800000u ? 0x7fc00000u : u; }
)";
struct Target {
    GLuint texture = 0, fbo = 0;
    Target() {
        texture = milk::gles::fixed::Tables::image(GL_RGBA32UI, side, side, GL_RGBA_INTEGER, GL_UNSIGNED_INT, nullptr);
        glGenFramebuffers(1, &fbo);
        glBindFramebuffer(GL_FRAMEBUFFER, fbo);
        glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, texture, 0);
        glViewport(0, 0, side, side);
        if (glCheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE) throw std::runtime_error("Incomplete target");
    }
    std::vector<uint32_t> draw(const std::string& fragment, const milk::gles::fixed::Tables& tables, GLuint image, GLuint sampler, bool repeats, GLenum kind = GL_TEXTURE_2D) {
        GLuint program = milk::gles::link(vertex, fragment.c_str());
        glUseProgram(program);
        const char* names[] = {"image", "md_curves", "md_squares"};
        for (int i = 0; i < 3; ++i) glUniform1i(glGetUniformLocation(program, names[i]), i);
        glUniform1i(glGetUniformLocation(program, "repeats"), repeats);
        tables.bind(1);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(kind, image);
        glBindSampler(0, sampler);
        glBindFramebuffer(GL_FRAMEBUFFER, fbo);
        glDrawArrays(GL_TRIANGLES, 0, 3);
        std::vector<uint32_t> result(side * side * 4);
        glReadPixels(0, 0, side, side, GL_RGBA_INTEGER, GL_UNSIGNED_INT, result.data());
        if (glGetError() != GL_NO_ERROR) throw std::runtime_error("GLES error");
        glDeleteProgram(program);
        glBindTexture(kind, 0);
        return result;
    }
};
/// A name of a test: its own results go to the file `own.u32`, to find a difference between two GPUs.
std::string kept;
void compare(const char* name, const std::vector<uint32_t>& own, const std::vector<uint32_t>& gpu) {
    if (kept == name) std::ofstream("own.u32", std::ios::binary).write(reinterpret_cast<const char*>(own.data()), own.size() * 4);
    uint64_t hash = 1469598103934665603u;
    size_t wrong = 0;
    for (size_t i = 0; i < own.size(); i += 4) {
        bool same = true;
        for (int k = 0; k < 3; ++k) {
            hash = (hash ^ own[i + k]) * 1099511628211u;
            same &= own[i + k] == gpu[i + k];
        }
        if (!same && wrong++ < 2)
            std::printf("  %s of %08x: %08x %08x %08x, GPU %08x %08x %08x\n", name, own[i + 3], own[i], own[i + 1], own[i + 2], gpu[i], gpu[i + 1], gpu[i + 2]);
    }
    std::printf("%s: %zu of %zu differ from this GPU, hash %016llx\n", name, wrong, own.size() / 4, static_cast<unsigned long long>(hash));
}
}

int main(int argc, char** argv) try {
    if (argc > 1) kept = argv[1];
    using namespace milk::gles;
    Context context(16, 16);
    std::cout << glGetString(GL_RENDERER) << ' ' << glGetString(GL_VERSION) << '\n';
    fixed::Tables tables;
    tables.initialize();
    Target target;
    const std::string native = "#version 300 es\nprecision highp float;\nprecision highp int;\nprecision highp sampler2D;\n#define MD_RCP(x) (1. / (x))\n";
    const std::string own = std::string("#version 300 es\n") + fixed::functions;
    for (const char* f : {"MD_RCP(x)", "inversesqrt(x)", "exp2(x)", "log2(x)", "sin(x)", "cos(x)"}) {
        const std::string body = std::string(numbers) + "void main() { float x = number(); result = uvec4(bits(" + f + "), 0u, 0u, floatBitsToUint(x)); }";
        compare(f, target.draw(own + body, tables, 0, 0, false), target.draw(native + body, tables, 0, 0, false));
    }
    std::mt19937 random(5);
    GLuint samplers[2];
    glGenSamplers(2, samplers);
    for (int i = 0; i < 2; ++i) {
        for (GLenum axis : {GL_TEXTURE_WRAP_S, GL_TEXTURE_WRAP_T, GL_TEXTURE_WRAP_R}) glSamplerParameteri(samplers[i], axis, i ? GL_REPEAT : GL_CLAMP_TO_EDGE);
    }
    const int sizes[][2] = {{256, 192}, {128, 96}, {1, 1}, {3, 5}, {640, 480}, {1280, 720}, {1920, 1088}, {853, 477}, {2048, 1536}};
    for (const auto& size : sizes) {
        std::vector<uint32_t> pixels(size[0] * size[1]);
        for (auto& p : pixels) p = random();
        const GLuint image = fixed::Tables::image(GL_RGBA8, size[0], size[1], GL_RGBA, GL_UNSIGNED_BYTE, pixels.data());
        for (int linear = 0; linear < 2; ++linear) for (int repeats = 0; repeats < 2; ++repeats) {
            glSamplerParameteri(samplers[repeats], GL_TEXTURE_MIN_FILTER, linear ? GL_LINEAR : GL_NEAREST);
            glSamplerParameteri(samplers[repeats], GL_TEXTURE_MAG_FILTER, linear ? GL_LINEAR : GL_NEAREST);
            const auto text = [&](const char* read) {
                return std::string("uniform highp sampler2D image;\nuniform bool repeats;\n") + numbers
                    + "void main() {\n// Every step is exact, so that each compiler gives the same places.\n"
                      "vec2 uv = vec2(random(4u) >> 9, random(5u) >> 9) * 2.384185791015625e-7 - .5;\n"
                      "if ((random(6u) & 7u) == 0u) uv = uv * 64. - 32.;\nif ((random(6u) & 0x1f00u) == 0u) uv.x = intBitsToFloat((random(6u) & 0x2000u) == 0u ? 0x7fc00000 : (random(6u) & 0x4000u) == 0u ? 0x7f800000 : 0x77f684df);\nif ((random(6u) & 24u) == 0u) uv = floor(uv * 1024.) / 1024.;\n"
                      "vec4 c = " + read + ";\nresult = uvec4(bits(c.x), bits(c.y), bits(c.w), floatBitsToUint(uv.x)); }";
            };
            const std::string name = std::string(linear ? "linear " : "nearest ") + (repeats ? "repeat " : "clamp ") + std::to_string(size[0]) + 'x' + std::to_string(size[1]);
            compare(name.c_str(), target.draw(own + fixed::filters + text(linear ? "md_linear(image, uv, repeats)" : "md_nearest(image, uv, repeats)"), tables, image, samplers[repeats], repeats),
                    target.draw(native + text("textureLod(image, uv, 0.)"), tables, image, samplers[repeats], repeats));
        }
        glDeleteTextures(1, &image);
    }
    // Levels of detail and volumes. The places in a block of 2x2 pixels are near to each other, at a random distance.
    const std::string places = R"(
uniform bool repeats;
float part(ivec2 p, uint salt) { return float(mixed(uint(p.y) * 1024u + uint(p.x) + salt * 0x100000u) >> 9) * 1.1920928955078125e-7; }
vec3 place() {
    ivec2 p = ivec2(gl_FragCoord.xy), q = p >> 1;
    MD_EXACT vec3 step = (vec3(part(p, 7u), part(p, 8u), part(p, 9u)) - .5) * intBitsToFloat((126 - int(part(q, 10u) * 9.)) << 23);
    MD_EXACT vec3 r = vec3(part(q, 11u), part(q, 12u), part(q, 13u)) + step;
    return r;
}
// Some places, or all of a block, are very large or not a number.
float special(float x, uint salt) {
    ivec2 p = ivec2(gl_FragCoord.xy);
    const int bits[8] = int[8](0x7fc00000, 0x7f800000, 0x7f800000 - 0x7fffffff - 1, 0x77f684df, 0x501502f9, 0x70000000, 0x6fffffff, 0x47888926);
    float one = part(p, salt) * 256., all = part(p >> 1, salt + 1u) * 256.;
    return one < 8. ? intBitsToFloat(bits[int(one)]) : all < 8. ? intBitsToFloat(bits[int(all)]) : x;
}
// Places from colors, as presets read them: often the same in some pixels of a block.
vec2 stored() {
    ivec2 p = ivec2(gl_FragCoord.xy), q = p >> 1;
    ivec2 c = ivec2(vec2(part(p, 30u), part(p, 31u)) * 256.), all = ivec2(vec2(part(q, 32u), part(q, 33u)) * 256.);
    c = part(p, 34u) < .3 ? all : part(p, 35u) < .4 ? min(all + (c & 3), 255) : part(p, 36u) < .3 ? ivec2(255) : c;
    return vec2(c * 154 + 26266) * 1.52587890625e-5;
}
// Places whose distance is near a number of 10 bits, where the last bits of a difference decide the level.
vec2 stepped() {
    ivec2 p = ivec2(gl_FragCoord.xy), q = p >> 1;
    ivec2 power = ivec2(vec2(part(q, 40u), part(q, 41u)) * 20.) - 6;
    MD_EXACT vec2 first = (vec2(part(q, 42u), part(q, 43u)) + 1.) * intBitsToFloat((126 - power) << 23);
    if ((p & 1) == ivec2(0)) return first;
    MD_EXACT vec2 r = first + floor(vec2(part(p, 44u), part(p, 45u)) * 1024. - 512.) * intBitsToFloat((118 - int(part(p, 46u) * 9.)) << 23);
    return r;
}
// Places on both sides of a power of 2, where the smaller one has a bit more. The difference keeps that bit.
vec2 crossing() {
    ivec2 p = ivec2(gl_FragCoord.xy), q = p >> 1;
    ivec2 power = ivec2(vec2(part(q, 50u), part(q, 51u)) * 20.) + 118;
    int range = 8 << int(part(q, 52u) * 14.);
    return intBitsToFloat((power << 23) + ivec2(vec2(part(p, 53u), part(p, 54u)) * float(range)) - range / 2);
}
)";
    const auto body = [&](const std::string& sampler, const std::string& read, const std::string& uv = "vec2(special(at.x, 20u), special(at.y, 22u))") {
        return "precision highp sampler3D;\nuniform highp " + sampler + " image;\n" + numbers + places
            + "void main() { vec3 at = place(); vec2 uv = " + uv + "; vec4 c = " + read + "; result = uvec4(bits(c.x), bits(c.y), bits(c.z), floatBitsToUint(uv.x)); }";
    };
    glPixelStorei(GL_UNPACK_ALIGNMENT, 4);
    for (const auto& size : {std::array{256, 256}, std::array{640, 480}, std::array{853, 477}, std::array{3, 5}, std::array{1920, 1088}}) {
        GLuint image = 0;
        glGenTextures(1, &image);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, image);
        const int count = int(std::log2(std::max(size[0], size[1]))) + 1;
        glTexStorage2D(GL_TEXTURE_2D, count, GL_RGBA8, size[0], size[1]);
        for (int i = 0; i < count; ++i) {
            const int w = std::max(1, size[0] >> i), h = std::max(1, size[1] >> i);
            std::vector<uint32_t> pixels(size_t(w) * h);
            for (auto& q : pixels) q = random();
            glTexSubImage2D(GL_TEXTURE_2D, i, 0, 0, w, h, GL_RGBA, GL_UNSIGNED_BYTE, pixels.data());
        }
        for (int linear = 0; linear < 2; ++linear) for (int repeats = 0; repeats < 2; ++repeats) {
            glSamplerParameteri(samplers[repeats], GL_TEXTURE_MIN_FILTER, linear ? GL_LINEAR_MIPMAP_LINEAR : GL_NEAREST_MIPMAP_NEAREST);
            glSamplerParameteri(samplers[repeats], GL_TEXTURE_MAG_FILTER, linear ? GL_LINEAR : GL_NEAREST);
            const std::string filter = std::string(linear ? "md_linear" : "md_nearest") + "(image, uv, repeats, ", n = "textureSize(image, 0)";
            const std::pair<const char*, std::string> reads[] = {
                {"texture(image, uv)", "md_levelOf(uv, " + n + ")"},
                {"texture(image, uv, -.7)", "md_levelOf(uv, " + n + ") + int(-.7 * 256.)"},
                {"textureLod(image, uv, at.z * 8. - 1.)", "int(floor((at.z * 8. - 1.) * 256.))"},
                {"textureGrad(image, uv, at.zx * .03125 - .015625, at.yz * .0625 - .03125)", "md_level(at.zx * .03125 - .015625, at.yz * .0625 - .03125, " + n + ")"}};
            for (const auto& [read, level] : reads) {
                const std::string name = std::string(linear ? "linear" : "nearest") + (repeats ? " repeat " : " clamp ") + std::to_string(size[0]) + 'x' + std::to_string(size[1]) + ' ' + read;
                compare(name.c_str(), target.draw(own + fixed::filters + fixed::levels + body("sampler2D", filter + level + ")"), tables, image, samplers[repeats], repeats),
                        target.draw(native + body("sampler2D", read), tables, image, samplers[repeats], repeats));
            }
            for (const std::string places : {"stored()", "stepped()", "crossing()"}) {
                const std::string name = std::string(linear ? "linear" : "nearest") + (repeats ? " repeat " : " clamp ") + std::to_string(size[0]) + 'x' + std::to_string(size[1]) + ' ' + places;
                compare(name.c_str(), target.draw(own + fixed::filters + fixed::levels + body("sampler2D", filter + reads[0].second + ")", places), tables, image, samplers[repeats], repeats),
                        target.draw(native + body("sampler2D", reads[0].first, places), tables, image, samplers[repeats], repeats));
            }
        }
        glDeleteTextures(1, &image);
    }
    for (int size : {32, 5}) {
        GLuint image = 0;
        glGenTextures(1, &image);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_3D, image);
        glTexStorage3D(GL_TEXTURE_3D, 1, GL_RGBA8, size, size, size);
        std::vector<uint32_t> pixels(size_t(size) * size * size);
        for (auto& q : pixels) q = random();
        glTexSubImage3D(GL_TEXTURE_3D, 0, 0, 0, 0, size, size, size, GL_RGBA, GL_UNSIGNED_BYTE, pixels.data());
        for (int linear = 0; linear < 2; ++linear) for (int repeats = 0; repeats < 2; ++repeats) {
            glSamplerParameteri(samplers[repeats], GL_TEXTURE_MIN_FILTER, linear ? GL_LINEAR_MIPMAP_LINEAR : GL_NEAREST_MIPMAP_NEAREST);
            glSamplerParameteri(samplers[repeats], GL_TEXTURE_MAG_FILTER, linear ? GL_LINEAR : GL_NEAREST);
            const std::string name = "volume " + std::to_string(size) + (linear ? " linear" : " nearest") + (repeats ? " repeat" : " clamp");
            compare(name.c_str(), target.draw(own + fixed::filters + fixed::levels + body("sampler3D", linear ? "md_linear(image, vec3(uv, special(at.z, 24u)), repeats)" : "md_nearest(image, vec3(uv, special(at.z, 24u)), repeats)"), tables, image, samplers[repeats], repeats, GL_TEXTURE_3D),
                    target.draw(native + body("sampler3D", "texture(image, vec3(uv, special(at.z, 24u)))"), tables, image, samplers[repeats], repeats, GL_TEXTURE_3D));
        }
        glDeleteTextures(1, &image);
    }
    // The values between the vertices of a mesh like that of the warp.
    glPixelStorei(GL_UNPACK_ALIGNMENT, 4);
    const std::string meshShader = std::string("#version 300 es\n") + milk::gles::placeVS;
    // A place far away has slopes that are small against it. A spike is a vertex with values near 10^spike: one slope is then much larger.
    for (const auto& [away, spike] : {std::pair{0.f, 0}, {1003.7f, 0}, {-30011.3f, 0}, {2.5e6f, 0}, {0.f, 4}, {0.f, 7}, {0.f, 10}, {0.f, 13}})
        for (const auto& size : {std::array{256, 192}, std::array{1024, 576}, std::array{853, 477}}) {
        constexpr int columns = 48, rows = 36;
        std::vector<float> vertices;
        std::vector<uint32_t> indices;
        const auto part = [&random] { return float(random() >> 8) * 5.9604644775390625e-8f; };
        for (int y = 0; y <= rows; ++y) for (int x = 0; x <= columns; ++x) {
            const float u = float(x) / columns, v = float(y) / rows;
            for (float f : {u * 2 - 1, 1 - v * 2, // A smooth zoom, a noise and a strong noise. The slopes of a smooth one differ much in size.
                         u * .98f + .004f * v * v + away, v * 1.02f - .003f * u - away, u, v, u + part() * .01f + away, v + part() * .01f, part(), part() * 6 - 3, part(), 1.f}) vertices.push_back(f);
            if (spike && random() % 6 == 0)
                for (float* f = &vertices.back() - 9; f < &vertices.back(); ++f) *f *= std::pow(10.f, float(spike) + part() * 2 - 1);
        }
        for (uint32_t y = 0; y < rows; ++y) for (uint32_t x = 0; x < columns; ++x) {
            const uint32_t a = y * (columns + 1) + x, b = a + 1, c = a + columns + 1, d = c + 1;
            for (uint32_t i : {a, b, c, b, d, c}) indices.push_back(i);
        }
        fixed::Mesh mesh;
        mesh.setIndices(indices.data(), int(indices.size()));
        mesh.update(vertices.data(), int(vertices.size() / 12), size[0], size[1], nullptr);
        for (const char* values : {"vUV", "vPolar", "vColor.xz"}) {
            const std::string fragment = own + fixed::planes + "layout(location = 0) out highp uvec4 result;\nvoid main() { vec2 v = " + values
                + "; result = uvec4(floatBitsToUint(v.x), floatBitsToUint(v.y), uint(md_triangle), uint(gl_FragCoord.x) + 1024u * uint(gl_FragCoord.y)); }";
            const GLuint program = milk::gles::link((meshShader + fixed::planesVS).c_str(), fragment.c_str());
            glUseProgram(program);
            glUniform2f(glGetUniformLocation(program, "center"), size[0] * .5f, size[1] * .5f);
            glUniform1i(glGetUniformLocation(program, "md_moving"), 3);
            glUniform1i(glGetUniformLocation(program, "md_still"), 4);
            mesh.moving.bind(3);
            mesh.still.bind(4);
            glBindFramebuffer(GL_FRAMEBUFFER, target.fbo);
            glViewport(0, 0, size[0], size[1]);
            const GLuint none[4] = {};
            glClearBufferuiv(GL_COLOR, 0, none);
            glBindVertexArray(mesh.array);
            glDrawArrays(GL_TRIANGLES, 0, mesh.count());
            std::vector<uint32_t> got(size[0] * size[1] * 4), want(got.size());
            glReadPixels(0, 0, size[0], size[1], GL_RGBA_INTEGER, GL_UNSIGNED_INT, got.data());
            glDeleteProgram(program);
            // The same calculation in C++, for the triangle that the GPU drew.
            const int first = values[1] == 'U' ? 0 : values[1] == 'P' ? 2 : 2, step = values[1] == 'C' ? 2 : 1;
            const auto& words = values[1] == 'P' ? mesh.still.words : mesh.moving.words;
            for (size_t i = 0; i < got.size(); i += 4) {
                const int32_t* block = words.data() + size_t(got[i + 2]) * 32;
                for (int k = 0; k < 2; ++k) {
                    milk::gpu::PackedPlane plane;
                    std::memcpy(plane.words, block + (first + k * step) * 4, 16);
                    std::memcpy(&plane.words[4], block + 24 + first + k * step, 4);
                    const float v = milk::gpu::value(plane, int(i / 4) % size[0], int(i / 4) / size[0]);
                    std::memcpy(&want[i + k], &v, 4);
                }
                want[i + 2] = got[i + 2];
            }
            compare(("planes " + std::string(values) + (away == 0 ? " " : " away " + std::to_string(int(away)) + ' ') + (spike ? "spike " + std::to_string(spike) + ' ' : "") + std::to_string(size[0]) + 'x' + std::to_string(size[1])).c_str(), got, want);
        }
    }
    // Lines, also with ends far outside of the picture. A pixel has the number of the last line on it.
    for (int power : {2, 5, 8, 12, 16, 20, 30, 45, 60, 110}) {
        const int width = 256, height = 192, count = 48;
        const auto part = [&random] { return float(random() >> 8) * 5.9604644775390625e-8f; };
        const float size = std::ldexp(1.f, power);
        std::vector<float> ends;
        for (int i = 0; i < count; ++i) {
            const float x = part() * 2 - 1, y = part() * 2 - 1, dx = (part() * 2 - 1) * size / 128, dy = (part() * 2 - 1) * size / 96;
            const bool inward = random() & 1, level = (random() & 7) == 0;
            for (float f : {inward ? x + dx : x, inward ? y + (level ? 0 : dy) : y, inward ? x : x + dx, inward ? y : y + (level ? 0 : dy)}) ends.push_back(f);
        }
        std::vector<uint32_t> own(size_t(width) * height * 4), want(own.size());
        for (int i = 0; i < count; ++i) {
            const auto place = [](float p, float center) {
                const volatile float product = p * center, sum = product + center;
                return std::nearbyint(sum * 256.);
            };
            const float* e = &ends[size_t(i) * 4];
            const milk::gpu::Line::Place from{{place(e[0], 128), place(e[1], 96)}}, to{{place(e[2], 128), place(e[3], 96)}};
            milk::gpu::Line::pixels(from, to, width, height, [&](int x, int y) { own[(size_t(y) * width + x) * 4] = uint32_t(i + 1); });
        }
        const GLuint program = milk::gles::link(R"(#version 300 es
layout(location = 0) in highp vec2 position;
flat out highp int line;
void main() { gl_Position = vec4(position, 0., 1.); line = gl_VertexID / 2; })", R"(#version 300 es
precision highp float;
flat in highp int line;
layout(location = 0) out highp uvec4 result;
void main() { result = uvec4(uint(line + 1), 0u, 0u, 0u); })");
        glUseProgram(program);
        GLuint array, buffer;
        glGenVertexArrays(1, &array);
        glGenBuffers(1, &buffer);
        glBindVertexArray(array);
        glBindBuffer(GL_ARRAY_BUFFER, buffer);
        glBufferData(GL_ARRAY_BUFFER, GLsizeiptr(ends.size() * 4), ends.data(), GL_STATIC_DRAW);
        glEnableVertexAttribArray(0);
        glVertexAttribPointer(0, 2, GL_FLOAT, GL_FALSE, 0, nullptr);
        glBindFramebuffer(GL_FRAMEBUFFER, target.fbo);
        glViewport(0, 0, width, height);
        const GLuint none[4] = {};
        glClearBufferuiv(GL_COLOR, 0, none);
        glDrawArrays(GL_LINES, 0, count * 2);
        glReadPixels(0, 0, width, height, GL_RGBA_INTEGER, GL_UNSIGNED_INT, want.data());
        glDeleteProgram(program);
        glDeleteBuffers(1, &buffer);
        glDeleteVertexArrays(1, &array);
        compare(("lines 2^" + std::to_string(power)).c_str(), own, want);
    }
    return 0;
} catch (const std::exception& e) {
    std::cerr << e.what() << '\n';
    return 1;
}
