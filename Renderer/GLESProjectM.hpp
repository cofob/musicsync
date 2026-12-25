#pragma once
#include "GLESPrograms.hpp"
#include "ProjectM.hpp"
#include <GLES3/gl3.h>
#include <cmath>
#include <cstddef>

/// The passes of projectM on OpenGL ES. They follow its order, since each one rounds to 8 bits: the last picture gets the motion
/// vectors and turns upside down, the mesh warps it, shapes and waves follow, and the composite goes into the older picture.
/// Pictures keep their alpha, which blending changes.
namespace milk::gles::projectm {
using namespace milk::projectm;
struct Surface {
    GLuint texture = 0, fbo = 0;
    int width = 0, height = 0;
    Surface() = default;
    Surface(const Surface&) = delete;
    Surface& operator=(const Surface&) = delete;
    ~Surface() { release(); }
    void release() {
        if (fbo) glDeleteFramebuffers(1, &fbo);
        if (texture) glDeleteTextures(1, &texture);
        fbo = texture = 0;
    }
    void initialize(int w, int h, GLenum format = GL_RGBA8) {
        release();
        width = w;
        height = h;
        glGenTextures(1, &texture);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, texture);
        glTexStorage2D(GL_TEXTURE_2D, 1, format, w, h);
        glGenFramebuffers(1, &fbo);
        glBindFramebuffer(GL_FRAMEBUFFER, fbo);
        glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, texture, 0);
        glClearColor(0, 0, 0, 0);
        glClear(GL_COLOR_BUFFER_BIT);
    }
    void drawTo() const {
        glBindFramebuffer(GL_FRAMEBUFFER, fbo);
        glViewport(0, 0, width, height);
    }
};

/// The pictures of one preset.
struct Canvas {
    Surface pictures[2], turned, motion, blurs[6];
    GLuint warped[2]{};
    /// The picture of the last frame before its composite.
    int last = 0;
    bool started = false;
    Canvas() = default;
    Canvas(const Canvas&) = delete;
    Canvas& operator=(const Canvas&) = delete;
    ~Canvas() { if (warped[0]) glDeleteFramebuffers(2, warped); }
    /// The picture of the last frame.
    const Surface& shown() const { return pictures[1 - last]; }
    void resize(int w, int h) {
        if (turned.width == w && turned.height == h) return;
        for (auto& p : pictures) p.initialize(w, h);
        turned.initialize(w, h);
        motion.initialize(w, h, GL_RG16F);
        if (!warped[0]) glGenFramebuffers(2, warped);
        attach();
        const auto sizes = blurSizes(w, h);
        for (int i = 0; i < 6; ++i) blurs[i].initialize(sizes[i].w, sizes[i].h, GL_RGB8);
        started = false;
    }
    /// The warp also writes where each pixel comes from.
    void attach() const {
        for (int i = 0; i < 2; ++i) {
            glBindFramebuffer(GL_FRAMEBUFFER, warped[i]);
            glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, pictures[i].texture, 0);
            glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT1, GL_TEXTURE_2D, motion.texture, 0);
            const GLenum both[] = {GL_COLOR_ATTACHMENT0, GL_COLOR_ATTACHMENT1};
            glDrawBuffers(2, both);
            if (glCheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE) fail("Incomplete framebuffer for motion vectors");
        }
    }
};

// projectM asks for medium precision everywhere, and some drivers then calculate with 16 bits.
inline constexpr char head[] = "#version 300 es\nprecision mediump float;\n";
inline constexpr char copyVS[] = R"(
layout(location=0) in vec2 place;
layout(location=1) in vec2 at;
out vec2 uv;
uniform ivec2 turn;
void main() {
    gl_Position = vec4(place, 0.0, 1.0);
    uv = at;
    if (turn.x > 0) uv.x = 1.0 - uv.x;
    if (turn.y > 0) uv.y = 1.0 - uv.y;
})";
inline constexpr char copyFS[] = R"(
in vec2 uv;
uniform sampler2D image;
out vec4 color;
void main() { color = texture(image, uv); })";
/// Also for the shader of a preset, so the translator of projectM gives the names of the outputs. A preset that has a uniform with the
/// name of one of these gets its value in projectM too. `motion`: zoom, its exponent, rotation, warp.
inline constexpr char warpVS[] = R"(
layout(location=0) in vec2 place;
layout(location=1) in vec2 polar;
layout(location=2) in vec4 motion;
layout(location=3) in vec2 center;
layout(location=4) in vec2 shift;
layout(location=5) in vec2 stretch;
uniform mat4 vertex_transformation;
uniform vec4 aspect;
uniform float warpTime;
uniform float warpScaleInverse;
uniform vec4 warpFactors;
uniform float decay;
out vec4 frag_COLOR;
out vec4 frag_TEXCOORD0;
out vec2 frag_TEXCOORD1;
void main() {
    gl_Position = vertex_transformation * vec4(place, 0.0, 1.0);
    float zoom = pow(motion.x, pow(motion.y, polar.x * 2.0 - 1.0));
    float nearer = 1.0 / zoom;
    float u = place.x * aspect.x * 0.5 * nearer + 0.5;
    float v = place.y * aspect.y * 0.5 * nearer + 0.5;
    vec2 original = vec2(place.x * 0.5 + 0.5, place.y * 0.5 + 0.5);
    u = (u - center.x) / stretch.x + center.x;
    v = (v - center.y) / stretch.y + center.y;
    u += motion.w * 0.0035 * sin(warpTime * 0.333 + warpScaleInverse * (place.x * warpFactors.x - place.y * warpFactors.w));
    v += motion.w * 0.0035 * cos(warpTime * 0.375 - warpScaleInverse * (place.x * warpFactors.z + place.y * warpFactors.y));
    u += motion.w * 0.0035 * cos(warpTime * 0.753 - warpScaleInverse * (place.x * warpFactors.y - place.y * warpFactors.z));
    v += motion.w * 0.0035 * sin(warpTime * 0.825 + warpScaleInverse * (place.x * warpFactors.x + place.y * warpFactors.w));
    float du = u - center.x;
    float dv = v - center.y;
    float c = cos(motion.z);
    float s = sin(motion.z);
    u = du * c - dv * s + center.x;
    v = du * s + dv * c + center.y;
    u -= shift.x;
    v -= shift.y;
    u = (u - 0.5) * aspect.z + 0.5;
    v = (v - 0.5) * aspect.w + 0.5;
    frag_COLOR = vec4(decay, decay, decay, 1.0);
    frag_TEXCOORD0.xy = vec2(u, v);
    frag_TEXCOORD0.zw = original;
    frag_TEXCOORD1 = polar;
})";
inline constexpr char warpFS[] = R"(
in vec4 frag_COLOR;
in vec4 frag_TEXCOORD0;
in vec2 frag_TEXCOORD1;
uniform sampler2D image;
layout(location=0) out vec4 color;
layout(location=1) out vec2 origin;
void main() {
    color = frag_COLOR * texture(image, frag_TEXCOORD0.xy);
    origin = frag_TEXCOORD0.xy;
})";
/// Every second vertex moves to where its pixel came from in the last frame.
inline constexpr char vectorVS[] = R"(
layout(location=0) in vec2 place;
layout(location=1) in vec4 tint;
layout(location=2) in int number;
uniform mat4 projection;
uniform float amount;
uniform float least;
uniform sampler2D origins;
out vec4 md_color;
void main() {
    vec2 at = place;
    if (number % 2 == 1) {
        vec2 origin = texture(origins, vec2(at.x, 1.0 - at.y)).xy;
        vec2 way = origin - at;
        way *= amount;
        float size = length(way);
        if (size > least) {}
        else if (size > 0.00000001f) {
            size = least / size;
            way *= size;
        } else {
            way = vec2(least);
        }
        at += way;
    }
    at = at * 2.0 - 1.0;
    at.y = -at.y;
    gl_Position = projection * vec4(at, 0.0, 1.0);
    md_color = tint;
})";
inline constexpr char gridVS[] = R"(
layout(location=0) in vec2 place;
layout(location=1) in vec4 tint;
layout(location=2) in vec2 at;
layout(location=3) in vec2 polar;
out vec4 frag_COLOR;
out vec2 frag_TEXCOORD0;
out vec2 frag_TEXCOORD1;
void main() {
    gl_Position = vec4(place, 0.0, 1.0);
    frag_COLOR = tint;
    frag_TEXCOORD0 = at;
    frag_TEXCOORD1 = polar;
})";
inline constexpr char plainVS[] = R"(
layout(location=0) in vec2 place;
layout(location=1) in vec4 tint;
uniform mat4 projection;
uniform float dotSize;
out vec4 md_color;
void main() {
    gl_Position = projection * vec4(place, 0.0, 1.0);
    gl_PointSize = dotSize;
    md_color = tint;
})";
inline constexpr char plainFS[] = R"(
in vec4 md_color;
out vec4 color;
void main() { color = md_color; })";
inline constexpr char pictureVS[] = R"(
layout(location=0) in vec2 place;
layout(location=1) in vec4 tint;
layout(location=2) in vec2 at;
uniform mat4 projection;
out vec4 md_color;
out vec2 uv;
void main() {
    gl_Position = projection * vec4(place, 0.0, 1.0);
    md_color = tint;
    uv = at;
})";
inline constexpr char pictureFS[] = R"(
in vec4 md_color;
in vec2 uv;
uniform sampler2D image;
out vec4 color;
void main() { color = md_color * texture(image, uv.st); })";
inline constexpr char blurVS[] = R"(
layout(location=0) in vec2 place;
layout(location=1) in vec2 at;
uniform int turn;
out vec2 uv;
void main() {
    gl_Position = vec4(place, 0.0, 1.0);
    uv = at;
    if (turn == 1) uv.y = 1.0 - uv.y;
})";
/// `texel`: size of the source and its inverse.
inline constexpr char blurAcrossFS[] = R"(
in vec2 uv;
uniform sampler2D image;
uniform vec4 texel;
uniform vec4 weights;
uniform vec4 taps;
uniform vec4 range;
out vec4 color;
void main() {
    vec2 at = uv.xy + texel.zw * vec2(1.0, 1.0);
    vec3 sum =
        (texture(image, at + vec2(taps.x * texel.z, 0)).xyz + texture(image, at + vec2(-taps.x * texel.z, 0)).xyz) * weights.x +
        (texture(image, at + vec2(taps.y * texel.z, 0)).xyz + texture(image, at + vec2(-taps.y * texel.z, 0)).xyz) * weights.y +
        (texture(image, at + vec2(taps.z * texel.z, 0)).xyz + texture(image, at + vec2(-taps.z * texel.z, 0)).xyz) * weights.z +
        (texture(image, at + vec2(taps.w * texel.z, 0)).xyz + texture(image, at + vec2(-taps.w * texel.z, 0)).xyz) * weights.w;
    sum.xyz *= range.z;
    sum.xyz = sum.xyz * range.x + range.y;
    color.xyz = sum;
    color.w = 1.0;
})";
inline constexpr char blurDownFS[] = R"(
in vec2 uv;
uniform sampler2D image;
uniform vec4 texel;
uniform vec4 weights;
uniform vec4 edge;
out vec4 color;
void main() {
    vec2 at = uv.xy + texel.zw * vec2(0, 0);
    vec3 sum =
        (texture(image, at + vec2(0, weights.z * texel.w)).xyz + texture(image, at + vec2(0, -weights.z * texel.w)).xyz) * weights.x +
        (texture(image, at + vec2(0, weights.w * texel.w)).xyz + texture(image, at + vec2(0, -weights.w * texel.w)).xyz) * weights.y;
    sum.xyz *= edge.x;
    float t = min(min(uv.x, uv.y), 1.0 - max(uv.x, uv.y));
    t = sqrt(t);
    t = edge.y + edge.z * clamp(t * edge.w, 0.0, 1.0);
    sum.xyz *= t;
    color.xyz = sum;
    color.w = 1.0;
})";
/// projectM multiplies images by their alpha, with a formula that also makes the bright colors of opaque ones one step darker.
inline constexpr char imageFS[] = R"(#version 300 es
precision highp float;
precision highp int;
uniform highp sampler2D image;
out vec4 color;
void main() {
    ivec4 c = ivec4(texelFetch(image, ivec2(gl_FragCoord.xy), 0) * 255. + .5);
    color = vec4(ivec4((c.rgb * c.a + 128) >> 8, c.a)) / 255.;
})";
/// The finished picture, whose first row is the bottom one.
inline constexpr char showFS[] = R"(#version 300 es
precision highp float;
uniform highp sampler2D image;
out vec4 color;
void main() {
    ivec2 at = ivec2(gl_FragCoord.xy);
    at.y = textureSize(image, 0).y - 1 - at.y;
    color = vec4(texelFetch(image, at, 0).rgb, 1.);
})";
/// Two of them. `effectSource` is between the parts.
inline constexpr char changeFS[] = R"(#version 300 es
precision highp float;
precision highp int;
uniform highp sampler2D image, second;
uniform int effect;
// The progress, then those of the effect.
uniform vec4 numbers;
out vec4 color;
vec3 older(vec2 at) { return textureLod(image, at, 0.).rgb; }
vec3 newer(vec2 at) { return textureLod(second, at, 0.).rgb; }
)";
inline constexpr char changeEnd[] = R"(
void main() {
    vec2 size = vec2(textureSize(image, 0));
    color = vec4(change(vec2(gl_FragCoord.x, size.y - gl_FragCoord.y), size, effect, numbers.x, numbers.yzw), 1.);
})";
inline constexpr char showVS[] = R"(#version 300 es
void main() { gl_Position = vec4(vec2((gl_VertexID << 1) & 2, gl_VertexID & 2) * 2. - 1., 0., 1.); })";

/// A shader of a preset.
struct Shader : Source {
    GLuint id = 0;
    programs::Key key;
    GLint vectors[MD_LAYER_VECTORS]{}, matrices[MD_LAYER_MATRICES]{};
    /// How many blurs the units had when the shader got their numbers.
    int numbered = -1;
    Shader() = default;
    Shader(const Shader&) = delete;
    Shader& operator=(const Shader&) = delete;
    ~Shader() { if (id) glDeleteProgram(id); }

    /// `finish` must follow before the shader is used.
    void start(int stage) {
        if (id) glDeleteProgram(id);
        id = programs::start("#version 300 es\n", (std::string("precision mediump float;\n") + (stage == MD_WARP ? warpVS : gridVS)).c_str(), glsl.c_str(), key);
        glsl = hlsl = {};
    }
    bool finish(std::string& message) {
        if (!programs::finish(id, key, message)) {
            id = 0;
            return false;
        }
        const auto at = [this](const std::string& name) { return glGetUniformLocation(id, name.c_str()); };
        vectors[0] = at("rand_frame");
        vectors[1] = at("rand_preset");
        for (int i = 0; i < 14; ++i) vectors[2 + i] = at("_c" + std::to_string(i));
        for (int i = 0; i < 8; ++i) vectors[16 + i] = at(std::string("_q") + char('a' + i));
        constexpr const char* kinds[]{"s", "d", "f", "vf", "uf", "rand"};
        for (int i = 0; i < 24; ++i) matrices[i] = at(std::string("rot_") + kinds[i / 4] + char('1' + i % 4));
        numbered = -1;
        return true;
    }
    /// `count`: the blurs of the preset, which all have a unit between those of the picture and the others.
    void number(int count) {
        if (numbered == count) return;
        numbered = count;
        eachUnit(count, [&](int place, const Unit* unit, int blur) {
            if (unit && unit->texture.kind == Texture::none) return;
            const GLint at = glGetUniformLocation(id, ("sampler_" + (unit ? unit->sampler : "blur" + std::to_string(blur + 1))).c_str());
            if (at >= 0) glUniform1i(at, place);
        });
    }
};

/// Both shaders of a preset.
struct Shaders {
    Shader stages[2];
    Randoms randoms;
    /// The images of the preset as projectM gives them to its shaders, by the textures of the loader.
    std::map<uintptr_t, std::unique_ptr<Surface>> images;

    int blurs(const MDLayers& frame) const { return milk::projectm::blurs(stages, frame); }
};

inline GLuint link(const std::string& vertex, const std::string& fragment) {
    const GLuint program = glCreateProgram();
    std::string message;
    const auto add = [&](GLenum type, const char* source) {
        const GLuint shader = glCreateShader(type);
        glShaderSource(shader, 1, &source, nullptr);
        glCompileShader(shader);
        GLint ok = 0;
        glGetShaderiv(shader, GL_COMPILE_STATUS, &ok);
        if (!ok) {
            char log[1024]{};
            glGetShaderInfoLog(shader, sizeof(log), nullptr, log);
            message += log;
        }
        glAttachShader(program, shader);
        glDeleteShader(shader);
    };
    add(GL_VERTEX_SHADER, vertex.c_str());
    add(GL_FRAGMENT_SHADER, fragment.c_str());
    glLinkProgram(program);
    GLint ok = 0;
    glGetProgramiv(program, GL_LINK_STATUS, &ok);
    if (!ok) {
        glDeleteProgram(program);
        fail("Pass: " + message);
    }
    return program;
}
/// Puts a picture into the bound framebuffer, whose first row is the top one.
class Presenter {
    GLuint show = link(showVS, showFS), change, samplers[2]{}, array = 0;

    void bind(GLuint picture, GLint filter, int place = 0) const {
        glActiveTexture(GL_TEXTURE0 + place);
        glBindTexture(GL_TEXTURE_2D, picture);
        glBindSampler(place, samplers[filter == GL_LINEAR]);
    }
    void cover() const {
        glDisable(GL_BLEND);
        glBindVertexArray(array);
        glDrawArrays(GL_TRIANGLES, 0, 3);
        glBindVertexArray(0);
    }
public:
    /// `changes`: two presets can be on screen.
    explicit Presenter(bool changes) : change(changes ? link(showVS, std::string(changeFS) + effectSource + changeEnd) : 0) {
        glGenSamplers(2, samplers);
        for (int i = 0; i < 2; ++i) {
            for (const GLenum filter : {GL_TEXTURE_MIN_FILTER, GL_TEXTURE_MAG_FILTER}) glSamplerParameteri(samplers[i], filter, i ? GL_LINEAR : GL_NEAREST);
            for (const GLenum side : {GL_TEXTURE_WRAP_S, GL_TEXTURE_WRAP_T}) glSamplerParameteri(samplers[i], side, GL_CLAMP_TO_EDGE);
        }
        glGenVertexArrays(1, &array);
    }
    Presenter(const Presenter&) = delete;
    Presenter& operator=(const Presenter&) = delete;
    ~Presenter() {
        glDeleteProgram(show);
        glDeleteProgram(change);
        glDeleteSamplers(2, samplers);
        glDeleteVertexArrays(1, &array);
    }
    void draw(GLuint picture) const {
        glUseProgram(show);
        bind(picture, GL_NEAREST);
        cover();
    }
    /// Both pictures while one preset changes to another.
    void draw(GLuint older, GLuint newer, const MDLayers& frame) const {
        const auto at = [this](const char* name) { return glGetUniformLocation(change, name); };
        const auto& n = frame.effectNumbers;
        glUseProgram(change);
        glUniform1i(at("second"), 1);
        glUniform1i(at("effect"), frame.effect);
        glUniform4f(at("numbers"), frame.progress, n[0], n[1], n[2]);
        bind(newer, GL_LINEAR, 1);
        bind(older, GL_LINEAR);
        cover();
    }
};

class Painter {
    GLuint noises[MD_LAYER_NOISES]{}, blank = 0;
    bool reference;
    GLuint copy, warp, vectors, plain, picture, across, down, multiply;
    /// Smooth and repeating or not, and exact.
    GLuint smooth[2]{}, sharp[2]{};
    enum { quad, mesh, lines, layers, grid, arrays };
    GLuint vaos[arrays]{}, buffers[arrays]{}, order = 0, gridOrder = 0;
    int columns = 0, rows = 0;
    // Of the interface: the first row is y = -1 in some draws of projectM and y = 1 in others.
    static constexpr GLfloat same[16]{1,0,0,0, 0,1,0,0, 0,0,1,0, 0,0,0,1}, turned[16]{1,0,0,0, 0,-1,0,0, 0,0,1,0, 0,0,0,1};

    static GLint at(GLuint program, const char* name) { return glGetUniformLocation(program, name); }
    void layout(int array, int stride, std::initializer_list<std::pair<int, int>> attributes) {
        glBindVertexArray(vaos[array]);
        glBindBuffer(GL_ARRAY_BUFFER, buffers[array]);
        int index = 0;
        for (const auto& [count, offset] : attributes) {
            glEnableVertexAttribArray(index);
            glVertexAttribPointer(index++, count, GL_FLOAT, GL_FALSE, stride, reinterpret_cast<const void*>(intptr_t(offset)));
        }
    }
    static void bind(GLuint texture, GLuint sampler, int unit = 0, GLenum target = GL_TEXTURE_2D) {
        glActiveTexture(GL_TEXTURE0 + unit);
        glBindTexture(target, texture);
        glBindSampler(unit, sampler);
    }
    GLuint noise(int index) {
        auto& id = noises[index];
        if (id) return id;
        const int side = index == 0 || index >= 4 ? 32 : 256, depth = index >= 4 ? side : 1;
        std::vector<uint32_t> pixels(size_t(side) * side * depth);
        md_layer_noise(index, reference, pixels.data());
        glGenTextures(1, &id);
        glActiveTexture(GL_TEXTURE0);
        const GLenum target = index >= 4 ? GL_TEXTURE_3D : GL_TEXTURE_2D;
        glBindTexture(target, id);
        if (index >= 4) {
            glTexStorage3D(target, 1, GL_RGBA8, side, side, side);
            glTexSubImage3D(target, 0, 0, 0, 0, side, side, side, GL_RGBA, GL_UNSIGNED_BYTE, pixels.data());
        } else {
            glTexStorage2D(target, 1, GL_RGBA8, side, side);
            glTexSubImage2D(target, 0, 0, 0, side, side, GL_RGBA, GL_UNSIGNED_BYTE, pixels.data());
        }
        return id;
    }
    /// Makes the images that the shaders need, before a pass has its own state.
    void prepare(Shaders& own) {
        for (const auto& shader : own.stages) for (const auto& unit : shader.units) {
            const auto& texture = unit.texture;
            if (texture.kind == Texture::noise) noise(texture.index);
            if (texture.kind != Texture::image) continue;
            auto& result = own.images[texture.id];
            if (result) continue;
            result = std::make_unique<Surface>();
            result->initialize(texture.width, texture.height);
            result->drawTo();
            glDisable(GL_BLEND);
            glUseProgram(multiply);
            bind(GLuint(texture.id), sharp[0]);
            glBindVertexArray(vaos[quad]);
            glDrawArrays(GL_TRIANGLES, 0, 3);
        }
    }
    /// Gives the shader of a preset its numbers and its textures.
    void use(Shaders& own, int stage, const float* values, const Canvas& canvas, int blurs) {
        auto& shader = own.stages[stage];
        glUseProgram(shader.id);
        shader.number(blurs);
        for (int i = 0; i < MD_LAYER_VECTORS; ++i) if (shader.vectors[i] >= 0) glUniform4fv(shader.vectors[i], 1, values + 4 * i);
        for (int i = 0; i < MD_LAYER_MATRICES; ++i)
            if (shader.matrices[i] >= 0) glUniformMatrix3x4fv(shader.matrices[i], 1, GL_FALSE, values + 4 * MD_LAYER_VECTORS + 12 * i);
        used = std::max(used, shader.eachUnit(blurs, [&](int place, const Unit* unit, int blur) {
            if (!unit) return bind(canvas.blurs[2 * blur + 1].texture, smooth[0], place);
            const auto& texture = unit->texture;
            if (texture.kind == Texture::none) return;
            const GLuint id = texture.kind == Texture::main ? canvas.turned.texture : texture.kind == Texture::noise ? noise(texture.index)
                : texture.kind == Texture::blank ? blank : own.images.at(texture.id)->texture;
            bind(id, (unit->smooth ? smooth : sharp)[unit->repeats], place, unit->isVolume() ? GL_TEXTURE_3D : GL_TEXTURE_2D);
            const bool main = texture.kind == Texture::main;
            const float w = float(main ? canvas.turned.width : texture.width), h = float(main ? canvas.turned.height : texture.height);
            for (const auto& name : {unit->size, Unit::brief(unit->size)})
                if (!name.empty()) if (const GLint place = at(shader.id, ("texsize_" + name).c_str()); place >= 0) glUniform4f(place, w, h, 1.f / w, 1.f / h);
        }));
    }
    /// The other passes bind the first unit only.
    int used = 0;
    void unbind() {
        for (; used > 1; --used) {
            bind(0, 0, used - 1);
            glBindTexture(GL_TEXTURE_3D, 0);
        }
        glActiveTexture(GL_TEXTURE0);
    }
    void turn(const Surface& from, const Surface& into) {
        into.drawTo();
        glDisable(GL_BLEND);
        glUseProgram(copy);
        bind(from.texture, sharp[1]);
        glUniform2i(at(copy, "turn"), 0, 1);
        glBindVertexArray(vaos[quad]);
        glDrawArrays(GL_TRIANGLE_STRIP, 0, 4);
    }
    /// The triangles go from the edges to the middle lines of the picture.
    void setMesh(int w, int h) {
        if (columns == w && rows == h) return;
        columns = w;
        rows = h;
        const auto list = meshOrder(w, h);
        glBindVertexArray(vaos[mesh]);
        glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, order);
        glBufferData(GL_ELEMENT_ARRAY_BUFFER, list.size() * 4, list.data(), GL_STATIC_DRAW);
    }
    static void blending(int kind) {
        static constexpr GLenum factors[][2]{{GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA}, {GL_SRC_ALPHA, GL_ONE}, {GL_ONE, GL_ZERO}, {GL_ONE, GL_ONE},
            {GL_ONE_MINUS_DST_COLOR, GL_ZERO}, {GL_ZERO, GL_DST_COLOR}, {GL_ZERO, GL_ONE_MINUS_DST_COLOR}, {GL_DST_COLOR, GL_ONE}};
        glEnable(GL_BLEND);
        glBlendFunc(factors[kind][0], factors[kind][1]);
    }
    void drawVectors(const Canvas& canvas, const MDLayers& frame) {
        struct Point { float x, y; int32_t number; };
        std::vector<Point> points(frame.vectorCount);
        for (int i = 0; i < frame.vectorCount; ++i) points[i] = {frame.vectors[2 * i], frame.vectors[2 * i + 1], i & 1};
        canvas.pictures[canvas.last].drawTo();
        blending(MD_LAYER_MIX);
        glUseProgram(vectors);
        glUniformMatrix4fv(at(vectors, "projection"), 1, GL_FALSE, turned);
        glUniform1f(at(vectors, "amount"), frame.vectorLength);
        glUniform1f(at(vectors, "least"), frame.vectorMinimum);
        bind(canvas.motion.texture, smooth[0]);
        glVertexAttrib4fv(1, frame.vectorColor);
        glLineWidth(1);
        glBindVertexArray(vaos[lines]);
        glBindBuffer(GL_ARRAY_BUFFER, buffers[lines]);
        glBufferData(GL_ARRAY_BUFFER, points.size() * sizeof(Point), points.data(), GL_STREAM_DRAW);
        glDrawArrays(GL_LINES, 0, frame.vectorCount);
    }
    void drawWarp(const Canvas& canvas, Shaders& own, const MDLayers& frame, int blurs) {
        glBindFramebuffer(GL_FRAMEBUFFER, canvas.warped[1 - canvas.last]);
        glViewport(0, 0, canvas.turned.width, canvas.turned.height);
        glDisable(GL_BLEND);
        setMesh(frame.columns, frame.rows);
        const GLuint program = frame.warpValues ? own.stages[MD_WARP].id : warp;
        if (frame.warpValues) use(own, MD_WARP, frame.warpValues, canvas, blurs);
        else glUseProgram(program);
        glUniformMatrix4fv(at(program, "vertex_transformation"), 1, GL_FALSE, turned);
        glUniform4fv(at(program, "aspect"), 1, frame.aspect);
        glUniform1f(at(program, "warpTime"), frame.warpTime);
        glUniform1f(at(program, "warpScaleInverse"), frame.warpScale);
        glUniform4fv(at(program, "warpFactors"), 1, frame.warpFactors);
        glUniform1f(at(program, "decay"), frame.decay);
        // Also with a shader: its first sampler of the picture, by name, then loses its own way to read it.
        bind(canvas.turned.texture, smooth[frame.wrap ? 1 : 0]);
        glBindVertexArray(vaos[mesh]);
        glBindBuffer(GL_ARRAY_BUFFER, buffers[mesh]);
        glBufferData(GL_ARRAY_BUFFER, (columns + 1) * (rows + 1) * MD_WARP_STRIDE, frame.mesh, GL_STREAM_DRAW);
        glDrawElements(GL_TRIANGLES, columns * rows * 6, GL_UNSIGNED_INT, nullptr);
        unbind();
    }
    void drawGrid(const Canvas& canvas, Shaders& own, const MDLayers& frame, int blurs) {
        glDisable(GL_BLEND);
        use(own, MD_COMP, frame.compValues, canvas, blurs);
        glBindVertexArray(vaos[grid]);
        glBindBuffer(GL_ARRAY_BUFFER, buffers[grid]);
        glBufferData(GL_ARRAY_BUFFER, frame.gridCount * MD_GRID_STRIDE, frame.grid, GL_STREAM_DRAW);
        if (!gridOrder) {
            glGenBuffers(1, &gridOrder);
            glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, gridOrder);
            glBufferData(GL_ELEMENT_ARRAY_BUFFER, frame.gridOrderCount * 4, frame.gridOrder, GL_STATIC_DRAW);
        }
        glDrawElements(GL_TRIANGLES, frame.gridOrderCount, GL_UNSIGNED_INT, nullptr);
        unbind();
    }
    void drawBlurs(const Canvas& canvas, const MDLayers& frame, int blurs) {
        glDisable(GL_BLEND);
        glBindVertexArray(vaos[quad]);
        const auto& [h, v] = blurWeights;
        for (int pass = 0; pass < blurs * 2; ++pass) {
            const auto& from = pass ? canvas.blurs[pass - 1] : canvas.pictures[canvas.last];
            const GLuint program = pass % 2 ? down : across;
            canvas.blurs[pass].drawTo();
            glUseProgram(program);
            bind(from.texture, smooth[0]);
            glUniform1i(at(program, "turn"), pass == 0);
            const float w = float(from.width), height = float(from.height);
            glUniform4f(at(program, "texel"), w, height, 1.f / w, 1.f / height);
            if (pass % 2 == 0) {
                glUniform4fv(at(program, "weights"), 1, h.weights);
                glUniform4fv(at(program, "taps"), 1, h.weights + 4);
                glUniform4f(at(program, "range"), frame.blurScale[pass / 2], frame.blurBias[pass / 2], h.scale, 0);
            } else {
                glUniform4f(at(program, "weights"), v.weights[0], v.weights[1], v.weights[6], v.weights[7]);
                glUniform4f(at(program, "edge"), v.scale, pass == 1 ? 1 - frame.blurEdge : 1, pass == 1 ? frame.blurEdge : 0, 5);
            }
            glDrawArrays(GL_TRIANGLE_STRIP, 4, 4);
        }
    }
    /// `sampler`: for the first draw with the picture. The others get `then`.
    void drawLayers(const MDLayers& frame, int first, int count, const Surface& main, GLuint sampler, GLuint then) {
        static constexpr GLenum modes[]{GL_POINTS, GL_LINES, GL_LINE_STRIP, GL_TRIANGLES, GL_TRIANGLES, GL_TRIANGLE_FAN, GL_LINE_LOOP, GL_TRIANGLE_STRIP};
        glBindVertexArray(vaos[layers]);
        bind(main.texture, sampler);
        for (int i = first; i < first + count; ++i) {
            const auto& d = frame.draws[i];
            if (d.texture) glBindSampler(0, std::exchange(sampler, then));
            const GLuint program = d.texture ? picture : plain;
            glUseProgram(program);
            glUniformMatrix4fv(at(program, "projection"), 1, GL_FALSE, same);
            if (!d.texture) glUniform1f(at(program, "dotSize"), d.pointSize);
            blending(d.blend);
            glDrawArrays(modes[d.primitive], d.first, d.count);
        }
    }
public:
    /// `same`: the noise is that of a comparison with projectM.
    explicit Painter(bool same) : reference(same) {
        const std::string start = head;
        copy = link(start + copyVS, start + copyFS);
        warp = link(start + warpVS, start + warpFS);
        vectors = link(start + vectorVS, start + plainFS);
        plain = link(start + plainVS, start + plainFS);
        picture = link(start + pictureVS, start + pictureFS);
        across = link(start + blurVS, start + blurAcrossFS);
        down = link(start + blurVS, start + blurDownFS);
        multiply = link(showVS, imageFS);
        const auto sampler = [](GLint filter, GLint wrap) {
            GLuint id = 0;
            glGenSamplers(1, &id);
            glSamplerParameteri(id, GL_TEXTURE_MIN_FILTER, filter);
            glSamplerParameteri(id, GL_TEXTURE_MAG_FILTER, filter);
            glSamplerParameteri(id, GL_TEXTURE_WRAP_S, wrap);
            glSamplerParameteri(id, GL_TEXTURE_WRAP_T, wrap);
            return id;
        };
        smooth[0] = sampler(GL_LINEAR, GL_CLAMP_TO_EDGE);
        smooth[1] = sampler(GL_LINEAR, GL_REPEAT);
        sharp[0] = sampler(GL_NEAREST, GL_CLAMP_TO_EDGE);
        sharp[1] = sampler(GL_NEAREST, GL_REPEAT);
        glGenVertexArrays(arrays, vaos);
        glGenBuffers(arrays, buffers);
        glGenBuffers(1, &order);
        // For copies, then for the blur.
        constexpr float corners[]{-1, 1, 0, 1, 1, 1, 1, 1, -1, -1, 0, 0, 1, -1, 1, 0, -1, -1, 0, 0, 1, -1, 1, 0, -1, 1, 0, 1, 1, 1, 1, 1};
        layout(quad, 16, {{2, 0}, {2, 8}});
        glBufferData(GL_ARRAY_BUFFER, sizeof(corners), corners, GL_STATIC_DRAW);
        layout(mesh, MD_WARP_STRIDE, {{2, 0}, {2, 8}, {4, 16}, {2, 32}, {2, 40}, {2, 48}});
        layout(layers, 32, {{2, 0}, {4, 16}, {2, 8}});
        layout(grid, MD_GRID_STRIDE, {{2, 0}, {4, 8}, {2, 24}, {2, 32}});
        glGenTextures(1, &blank);
        glBindTexture(GL_TEXTURE_2D, blank);
        const uint8_t black[]{0, 0, 0, 255};
        glTexStorage2D(GL_TEXTURE_2D, 1, GL_RGBA8, 1, 1);
        glTexSubImage2D(GL_TEXTURE_2D, 0, 0, 0, 1, 1, GL_RGBA, GL_UNSIGNED_BYTE, black);
        glBindVertexArray(vaos[lines]);
        glBindBuffer(GL_ARRAY_BUFFER, buffers[lines]);
        glEnableVertexAttribArray(0);
        glVertexAttribPointer(0, 2, GL_FLOAT, GL_FALSE, 12, nullptr);
        glEnableVertexAttribArray(2);
        glVertexAttribIPointer(2, 1, GL_INT, 12, reinterpret_cast<const void*>(8));
        glBindVertexArray(0);
    }
    Painter(const Painter&) = delete;
    Painter& operator=(const Painter&) = delete;
    ~Painter() {
        for (const GLuint program : {copy, warp, vectors, plain, picture, across, down, multiply}) glDeleteProgram(program);
        glDeleteSamplers(2, smooth);
        glDeleteSamplers(2, sharp);
        glDeleteVertexArrays(arrays, vaos);
        glDeleteBuffers(arrays, buffers);
        glDeleteBuffers(1, &order);
        glDeleteBuffers(1, &gridOrder);
        glDeleteTextures(1, &blank);
        glDeleteTextures(MD_LAYER_NOISES, noises);
    }

    /// Draws a frame and returns its picture, whose first row is the bottom one. `before`: of the preset on screen, whose last picture
    /// this one continues.
    const Surface& draw(Canvas& canvas, Shaders& own, const MDLayers& frame, int w, int h, const Canvas* before) {
        const int blurs = own.blurs(frame);
        glDisable(GL_CULL_FACE);
        glDisable(GL_DEPTH_TEST);
        glDisable(GL_SCISSOR_TEST);
        glDisable(GL_DITHER);
        glColorMask(GL_TRUE, GL_TRUE, GL_TRUE, GL_TRUE);
        glBlendEquation(GL_FUNC_ADD);
        canvas.resize(w, h);
        prepare(own);
        if (before && before->turned.width == w && before->turned.height == h) {
            turn(before->shown(), canvas.turned);
            turn(canvas.turned, canvas.pictures[canvas.last]);
        }
        auto& next = canvas.pictures[1 - canvas.last];
        if (canvas.started && frame.vectorCount) drawVectors(canvas, frame);
        turn(canvas.pictures[canvas.last], canvas.turned);
        drawWarp(canvas, own, frame, blurs);
        drawBlurs(canvas, frame, blurs);
        next.drawTo();
        glBindVertexArray(vaos[layers]);
        glBindBuffer(GL_ARRAY_BUFFER, buffers[layers]);
        glBufferData(GL_ARRAY_BUFFER, frame.vertexCount * 32, frame.vertices, GL_STREAM_DRAW);
        glLineWidth(1);
        // projectM makes the pictures of the blur in the first frame, and forgets where it draws: this frame then has no shapes and waves.
        // Its blur also leaves a sampler behind, which the first shape with the picture then uses.
        if (canvas.started || !blurs) drawLayers(frame, 0, frame.drawCount, canvas.turned, blurs ? smooth[0] : sharp[1], sharp[1]);
        turn(next, canvas.turned);
        auto& result = canvas.pictures[canvas.last];
        result.drawTo();
        if (frame.compValues) drawGrid(canvas, own, frame, blurs);
        else {
            drawLayers(frame, frame.drawCount, frame.compositeCount, canvas.turned, smooth[0], smooth[0]);
            // This composite is upside down.
            turn(result, canvas.turned);
            std::swap(result.texture, canvas.turned.texture);
            std::swap(result.fbo, canvas.turned.fbo);
            canvas.attach();
        }
        canvas.last = 1 - canvas.last;
        canvas.started = true;
        return canvas.shown();
    }
};
}
