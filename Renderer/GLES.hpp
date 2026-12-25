#pragma once
#include "Scene.hpp"
#include "GLESBrightness.hpp"
#include "GLESFixed.hpp"
#include "GLESPrograms.hpp"
#include "GLESButterchurn.hpp"
#include "GLESProjectM.hpp"
#include <GLES3/gl3.h>
#include <cmath>
#include <cstdio>
#include <cstring>
#include <functional>
#include <optional>

namespace milk::gles {
/// The first line of a shader that calculates like the original: `MD_JOIN` is a product and a sum with one rounding,
/// `MD_EXACT` keeps the order of the operations, and `MD_KEEP` hides a result from the compiler where nothing else keeps it.
/// Without OpenGL ES 3.2 or its extension only `fixed::keepsOrder` and the exact profile do this, else the last bits can differ.
inline std::string versionLine() {
    std::string names = "#define MD_EXACT precise\n#define MD_JOIN(a,b,c) fma(a,b,c)\n#define MD_KEEP(x) (x)\n";
    const auto vendor = reinterpret_cast<const char*>(glGetString(GL_VENDOR));
    // The compiler of NVIDIA makes a product and a sum of some `fma`, even with `precise`, unless it gets the option. With the option
    // it takes `clamp(x, 0., 1.)` for x itself where a shader reads both.
    if (vendor && std::strstr(vendor,"NVIDIA")) names += R"(#pragma optionNV(fastmath off)
highp float md_saturate(highp float x) { return x > 0. ? (x < 1. ? x : 1.) : 0.; }
highp vec2 md_saturate(highp vec2 x) { return vec2(md_saturate(x.x), md_saturate(x.y)); }
highp vec3 md_saturate(highp vec3 x) { return vec3(md_saturate(x.xy), md_saturate(x.z)); }
highp vec4 md_saturate(highp vec4 x) { return vec4(md_saturate(x.xy), md_saturate(x.zw)); }
#define saturate(a) md_saturate(a)
)";
    int major = 3, minor = 0;
    if (auto text = reinterpret_cast<const char*>(glGetString(GL_VERSION))) std::sscanf(text,"OpenGL ES %d.%d",&major,&minor);
    if (major * 10 + minor >= 32) return "#version 320 es\n" + names;
    auto extensions = reinterpret_cast<const char*>(glGetString(GL_EXTENSIONS));
    if (major * 10 + minor >= 31 && extensions && std::strstr(extensions,"GL_EXT_gpu_shader5"))
        return "#version 310 es\n#extension GL_EXT_gpu_shader5 : require\n" + names;
    if (fixed::enabled()) return std::string("#version 300 es\n") + fixed::raw() + fixed::keeping + (fixed::joinsItself() ? fixed::joiningItself : fixed::joining);
    if (fixed::keepsOrder()) return std::string("#version 300 es\n") + fixed::raw() + fixed::keeping + fixed::joiningItself;
    return "#version 300 es\n" + std::string("#define MD_EXACT\n#define MD_JOIN(a,b,c) ((a)*(b)+(c))\n#define MD_KEEP(x) (x)\n");
}
/// One for each profile.
template<int profile> const std::string& versionLine() {
    static const std::string line = versionLine();
    return line;
}
inline const char* exactVersion() {
    return (fixed::enabled() ? versionLine<2>() : fixed::keepsOrder() ? versionLine<1>() : versionLine<0>()).c_str();
}

/// Starts to make a program. Some drivers do that on other threads until the first question about it.
inline GLuint link(const char* vertex, const char* fragment) {
    programs::Key key;
    const GLuint program = programs::start(exactVersion(), vertex, fragment, key);
    std::string message;
    if (!programs::finish(program, key, message)) fail(message);
    return program;
}

struct Image {
    GLuint texture = 0, fbo = 0;
    int width = 0, height = 0;
    GLenum target = GL_TEXTURE_2D;
    Image() = default;
    Image(const Image&) = delete;
    Image& operator=(const Image&) = delete;
    ~Image() {
        if (fbo) glDeleteFramebuffers(1, &fbo);
        if (texture) glDeleteTextures(1, &texture);
    }
    void initialize(int w, int h, const uint8_t* bytes = nullptr, int depth = 1, bool mipmapped = true, bool noise = false) {
        width = w;
        height = h;
        target = depth == 1 ? GL_TEXTURE_2D : GL_TEXTURE_3D;
        glGenTextures(1, &texture);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(target, texture);
        auto levels = mipmapped ? static_cast<int>(std::log2(std::max(w, h))) + 1 : 1;
        if (depth == 1) {
            glTexStorage2D(target, levels, GL_RGBA8, w, h);
            if (bytes) glTexSubImage2D(target, 0, 0, 0, w, h, GL_RGBA, GL_UNSIGNED_BYTE, bytes);
        } else {
            glTexStorage3D(target, levels, GL_RGBA8, w, h, depth);
            glTexSubImage3D(target, 0, 0, 0, 0, w, h, depth, GL_RGBA, GL_UNSIGNED_BYTE, bytes);
        }
        if (!bytes) {
            glGenFramebuffers(1, &fbo);
            glBindFramebuffer(GL_FRAMEBUFFER, fbo);
            glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, target, texture, 0);
            if (glCheckFramebufferStatus(GL_FRAMEBUFFER) != GL_FRAMEBUFFER_COMPLETE)
                fail("Incomplete MilkDrop framebuffer");
            glClearColor(0, 0, 0, 1);
            glClear(GL_COLOR_BUFFER_BIT);
            glBindFramebuffer(GL_FRAMEBUFFER, 0);
        }
        if (mipmapped && bytes && depth == 1) {
            eachMipLevel(bytes, w, h, noise, [&](int level, int lw, int lh, const uint8_t* data) {
                glTexSubImage2D(target, level, 0, 0, lw, lh, GL_RGBA, GL_UNSIGNED_BYTE, data);
            });
        } else if (mipmapped) {
            glGenerateMipmap(target);
        }
        glBindTexture(target, 0);
    }
    void bind(int index, GLuint sampler) const {
        glActiveTexture(GL_TEXTURE0 + index);
        glBindTexture(target, texture);
        glBindSampler(index, sampler);
    }
    void mips() const {
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(target, texture);
        glGenerateMipmap(target);
        glBindTexture(target, 0);
    }
    void drawTo() const {
        glBindFramebuffer(GL_FRAMEBUFFER, fbo);
        glViewport(0, 0, width, height);
    }
    /// For a pass that covers all of it. Mobile GPUs draw in tiles, and each would first read the old picture.
    void replace() const {
        drawTo();
        constexpr GLenum color = GL_COLOR_ATTACHMENT0;
        glInvalidateFramebuffer(GL_FRAMEBUFFER, 1, &color);
    }
};

// MD_PARTS: see FixedPart in HLSLTranslator.swift. The composite without a shader can need the colors of the corners for its
// passes (`fixedPasses` in SceneSimulation.swift). The GPU interpolates them, as it does for the original.
inline constexpr char meshVersion[] = "#version 300 es\n";
/// Where Direct3D 9 puts a vertex: its viewport rounds the product with half the size, the sum with the center and the half
/// pixel that lies between its pixels and ours one after another, and the rasterizer rounds to 1/256 pixel, a half to even.
/// Without the last step here, the viewport of OpenGL moves some vertices by one step, and other pixels are covered.
/// `zero` keeps compilers without `precise` from joining the product and the sum.
inline constexpr char placeVS[] = R"(
uniform vec2 center;
uniform ivec2 zero;
vec2 placed(vec2 p) {
    MD_EXACT vec2 product = intBitsToFloat(floatBitsToInt(p * center) ^ zero);
    MD_EXACT vec2 sum = MD_KEEP(product + center);
    MD_EXACT vec2 pixel = MD_KEEP(sum + .5);
    return roundEven(pixel * 256.) / 256. / center - 1.;
}
)";
inline constexpr char meshVS[] = R"(
layout(location=0) in vec2 position;
layout(location=1) in vec2 uv;
layout(location=2) in vec2 original;
layout(location=3) in vec4 color;
layout(location=4) in vec2 polar;
#if (MD_PARTS & 2) != 0
uniform vec4 corners[16];
out vec3 v_hue_a;
out vec3 v_hue_b;
#if (MD_PARTS & 1) != 0
out vec3 v_hue_c;
out vec3 v_hue_d;
#endif
#endif
out vec2 vUV;
out vec2 vOriginal;
out vec4 vColor;
out vec2 vPolar;
void main() {
    gl_Position = vec4(placed(vec2(position.x, -position.y)), 0., 1.);
    vUV = uv; vOriginal = original; vColor = color; vPolar = polar;
#if (MD_PARTS & 2) != 0
    // The two triangles meet on the diagonal from the top left.
    float low = min(uv.x, uv.y);
    vec4 share = vec4(uv.y - low, low, 1. - max(uv.x, uv.y), uv.x - low);
#define HUE(i) (share.x*corners[i] + share.y*corners[i+1] + share.z*corners[i+2] + share.w*corners[i+3]).rgb
    v_hue_a = HUE(0);
    v_hue_b = HUE(4);
#if (MD_PARTS & 1) != 0
    v_hue_c = HUE(8);
    v_hue_d = HUE(12);
#endif
#endif
})";
inline constexpr char geometryVS[] = R"(
layout(location=0) in vec2 position;
layout(location=1) in vec2 uv;
layout(location=2) in vec4 color;
uniform vec4 params;
uniform vec2 frame;  // whether the place is one of Direct3D 9, the way back of a thick line
#ifdef MD_PLANES
uniform ivec2 triangles;  // the first vertex of the draw, and the first of its planes (GLESFixed.hpp)
// Not in the other program, although it would do no harm by the standard: with a flat value, ANGLE on Direct3D 11 (the usual
// WebGL of Windows) loses the colors of the lines that a program draws after triangles.
flat out highp int md_triangle;
#endif
out vec4 lineColor;
out vec2 lineUV;
void main() {
#ifdef MD_PLANES
    md_triangle = (gl_VertexID - triangles.x) / 3 + triangles.y;
#endif
    MD_EXACT vec2 p = MD_KEEP(position + params.xy);
    p.x = p.x - frame.y;
    if (frame.x > 0.) p = placed(p);
    gl_Position = vec4(p, 0., 1.);
    gl_Position.y *= params.w;
    lineColor = color;
    lineUV = uv;
    gl_PointSize = params.z;
})";
inline constexpr char geometryFS[] = R"(#version 300 es
precision highp float;
uniform highp sampler2D image;
uniform bool textured;
in vec4 lineColor;
in vec2 lineUV;
out vec4 outputColor;
void main() {
    // A joined draw can have both kinds (GeometryBatch.plain).
    vec4 c = textured && lineUV.x > -1e9 ? texture(image, lineUV) * lineColor : lineColor;
    outputColor = clamp(c, 0., 1.);
})";
inline constexpr char quadVS[] = R"(#version 300 es
out vec2 uv;
void main() {
    uv = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
    gl_Position = vec4(uv * 2. - 1., 0., 1.);
})";
/// A picture between two steps of the effect.
inline constexpr char mixFS[] = R"(#version 300 es
precision highp float;
in vec2 uv;
uniform highp sampler2D image;
uniform highp sampler2D previous;
uniform float phase;
out vec4 color;
void main() {
    ivec2 at = ivec2(gl_FragCoord.xy);
    color = mix(texelFetch(previous, at, 0), texelFetch(image, at, 0), phase);
})";
inline constexpr char blurVS[] = R"(#version 300 es
uniform vec4 shift;
out vec2 uv;
void main() {
    uv = vec2(gl_VertexID & 1, gl_VertexID >> 1);
    gl_Position = vec4(uv.x * 2. - 1. + shift.z, 1. - uv.y * 2. + shift.w, 0., 1.);
})";
inline constexpr char blurFS[] = R"(#version 300 es
precision highp float;
in vec2 uv;
out vec4 outputColor;
uniform highp sampler2D source;
uniform vec4 params;
uniform vec4 shift;
uniform float edge;
uniform float scale;
uniform vec4 weights;
uniform vec4 taps;
vec3 pairAt(vec2 at, float tap) {
    vec2 a = at, b = at;
    if (params.x > 0.) { a.x = MD_JOIN(tap, params.x, at.x); b.x = MD_JOIN(-tap, params.x, at.x); }
    else { a.y = MD_JOIN(tap, params.y, at.y); b.y = MD_JOIN(-tap, params.y, at.y); }
    MD_EXACT vec3 pair = textureLod(source, a, 0.).rgb + textureLod(source, b, 0.).rgb;
    return MD_KEEP(pair);
}
void main() {
    // The order, the constants and the joined operations of the original: many results lie on x.5.
    MD_EXACT vec3 c;
    MD_EXACT vec2 at = MD_KEEP(uv + shift.xy);
    if (params.x > 0.) {
        c = MD_KEEP(pairAt(at, taps.y) * weights.y);
        c = MD_JOIN(pairAt(at, taps.x), vec3(weights.x), c);
        c = MD_JOIN(pairAt(at, taps.z), vec3(weights.z), c);
        c = MD_JOIN(pairAt(at, taps.w), vec3(weights.w), c);
        c = MD_KEEP(c * scale);
        c = MD_JOIN(c, vec3(params.z), vec3(params.w));
    } else {
        c = MD_KEEP(pairAt(at, taps.w) * weights.y);
        c = MD_JOIN(pairAt(at, taps.z), vec3(weights.x), c);
        c = MD_KEEP(c * scale);
        MD_EXACT float e = 1. / inversesqrt(abs(min(1. - max(uv.x, uv.y), min(uv.y, uv.x))));
        c = MD_KEEP(c * MD_JOIN(edge, clamp(e * 5., 0., 1.), 1. - edge));
    }
    // As `md_stored` in NativeShader.swift.
    outputColor = vec4((floor(floor(clamp(c, 0., 1.) * 4096.) * (255. / 4096.) + .4999) + .25) / 255., 1.);
})";

using ImagePtr = std::shared_ptr<Image>;
using Loader = std::function<ImagePtr(const fs::path&)>;

struct Program {
    GLuint id = 0;
    programs::Key key;
    struct Binding { int slot, sampler; };
    std::vector<Binding> units;
    std::array<ImagePtr, textureCount> assets{};
    // The default composite has parts that a frame may not need (FixedPart in HLSLTranslator.swift).
    static constexpr char partsKey[] = "#define MD_PARTS ";
    std::string fixed;
    int parts = 0;
    GLint corners = -1, center = -1, repeats = -1, rest = -1;
    // The text of the variant for a mesh with corners that have no place, and the program once a frame needed it.
    mutable std::string missingSource;
    mutable std::unique_ptr<Program> missing;
    mutable bool missingWaits = false;  // for its compiler
    ~Program() { if (id) glDeleteProgram(id); }

    static std::string withParts(const std::string& source, int parts) {
        const size_t at = source.find(partsKey) + sizeof(partsKey) - 1;
        return source.substr(0, at) + std::to_string(parts) + source.substr(source.find('\n', at));
    }
    static int partsOf(const void* uniforms) {
        const auto* bytes = static_cast<const char*>(uniforms);
        float v[12], last[2];
        std::memcpy(v, bytes + MD_FIXED_OFFSET, sizeof(v));
        std::memcpy(&last[0], bytes + MD_USER_TEXSIZE_OFFSET + 4 * 16 + 12, 4);
        std::memcpy(&last[1], bytes + MD_USER_TEXSIZE_OFFSET + 12 * 16 + 12, 4);
        return (v[3] > .001f ? 1 : 0) | (v[5] > .001f ? 2 : 0) | (v[7] > 0 ? 4 : 0) | (last[0] + last[1] > 0 ? 8 : 0)
            | (v[8] != 0 || v[9] != 0 || v[10] != 0 || v[11] != 0 ? 16 : 0);
    }

    /// `finish` must follow before the program is used.
    void start(int stage, const char* source) {
        if (id) glDeleteProgram(id);
        id = 0;
        units.clear();
        fixed.clear();
        missingSource.clear();
        if (const char* found = std::strstr(source, partsKey)) {
            fixed = source;
            parts = std::atoi(found + sizeof(partsKey) - 1);
        }
        if (stage == MD_WARP && std::strstr(source, "#ifdef MD_MISSING")) {
            missingSource = source;
            missingSource.insert(missingSource.find('\n') + 1, "#define MD_MISSING 1\n");
        }
        if (fixed::enabled()) id = programs::start(exactVersion(), (std::string(meshVersion) + placeVS + fixed::planesVS).c_str(), fixed::shader(source).c_str(), key);
        else {
            std::string text = source;
            if (fixed::keepsOrder()) fixed::keep(text);
            id = programs::start(exactVersion(), (meshVersion + (partsKey + std::to_string(parts)) + placeVS + meshVS).c_str(), text.c_str(), key);
        }
    }
    /// `message`: why there is no program.
    bool finish(std::string& message) {
        if (!programs::finish(id, key, message)) {
            id = 0;
            return false;
        }
        const auto refuse = [&](const char* why) {
            message = why;
            glUseProgram(0);
            glDeleteProgram(std::exchange(id, 0));
            return false;
        };
        corners = glGetUniformLocation(id, "corners");
        center = glGetUniformLocation(id, "center");
        glUseProgram(id);
        GLuint block = glGetUniformBlockIndex(id, "Frame");
        if (block != GL_INVALID_INDEX) glUniformBlockBinding(id, block, 0);
        GLint count = 0;
        glGetProgramiv(id, GL_ACTIVE_UNIFORMS, &count);
        for (int i = 0; i < count; ++i) {
            char key[96]{};
            GLint size;
            GLenum type;
            glGetActiveUniform(id, i, sizeof(key), nullptr, &size, &type, key);
            if (type != GL_SAMPLER_2D && type != GL_SAMPLER_3D) continue;
            if (std::strncmp(key, "md_tex", 6)) return refuse("Unexpected sampler");
            char* mode;
            int slot = static_cast<int>(std::strtol(key + 6, &mode, 10));
            if (*mode != '_' || slot < 0 || slot >= textureCount) return refuse("Invalid texture slot");
            ++mode;
            int sampler = !std::strcmp(mode, "smain") ? 0 : !std::strcmp(mode, "fw") ? 1 :
                          !std::strcmp(mode, "fc") ? 2 : !std::strcmp(mode, "pw") ? 3 : 4;
            glUniform1i(glGetUniformLocation(id, key), static_cast<GLint>(units.size()));
            units.push_back({slot, sampler});
        }
        if (fixed::enabled()) {
            repeats = glGetUniformLocation(id, "md_repeats");
            rest = glGetUniformLocation(id, "md_rest");
            int unit = static_cast<int>(units.size());
            for (const char* name : {"md_curves", "md_squares", "md_moving", "md_still", "md_hues"}) glUniform1i(glGetUniformLocation(id, name), unit++);
        }
        glUseProgram(0);
        return true;
    }
    bool compile(int stage, const char* source) {
        std::string message;
        start(stage, source);
        return finish(message);
    }
    /// The program for this mesh. Few presets ever have corners without a place (NaN), so their variant waits for them. Its compiler needs
    /// 0.3 s: `patient` waits for it, otherwise the frames until then have the usual program.
    const Program& forMesh(const float* vertices, int count, bool patient) const {
        if (missingSource.empty() && !missing) return *this;
        constexpr int stride = MD_MESH_STRIDE / sizeof(float), place = 2;
        bool found = false;
        for (int i = 0; i < count && !found; ++i) found = std::isnan(vertices[i * stride + place]) || std::isnan(vertices[i * stride + place + 1]);
        if (!found) return *this;
        if (!missing) {
            auto made = std::make_unique<Program>();
            const auto source = std::move(missingSource);
            missingSource.clear();
            made->start(MD_COMP, source.c_str());
            missing = std::move(made);
            missingWaits = true;
        }
        if (missingWaits) {
            if (!patient && !programs::ready(missing->id)) return *this;
            std::string message;
            missing->finish(message);
            missingWaits = false;
        }
        return missing->id ? *missing : *this;
    }
};

struct Programs {
    static constexpr bool hasLayers = true;
    Program passes[2];
    Textures directories;
    Loader loader;
    std::map<fs::path, ImagePtr> images;
    /// The shaders and the pictures of a preset in projectM's mode, and the pictures of the preset before it until its first frame.
    projectm::Shaders layers;
    std::shared_ptr<projectm::Canvas> canvas, before;
    /// The same in butterchurn's mode.
    butterchurn::Shaders churn;
    std::string log;
    /// See `Preset::load`.
    bool later = false;
    /// The kind of the shader that each stage has. `waiting`: its compiler has no answer yet.
    enum class Kind { original, projectm, butterchurn } kinds[2]{};
    bool waiting[2]{};
    /// Only asks for the images: every shader gets a yes without a compiler, and `begin` starts them.
    bool asking = false;
    std::string asked[2];
    explicit Programs(Loader decode) : loader(std::move(decode)) {}
    void follow(const Programs& last) { before = last.canvas ? last.canvas : last.before; }
    static Dimensions size(const Image& image) { return {image.width, image.height}; }
    bool compile(int stage, const char* text) {
        passes[stage].assets = {};
        if (asking) asked[stage] = text;
        return begin(stage, Kind::original, text);
    }
    bool layer(int stage, const MDLayerShader& shader) {
        if (shader.mode == MD_MODE_BUTTERCHURN) return churnLayer(stage, shader.text);
        const bool known = layers.stages[stage].describe(shader, [this](const std::string& name, bool any) {
            projectm::Texture result;
            const auto path = any ? directories.pick(name) : directories.find(name);
            if (path.empty() || !loader) return result;
            auto& asset = images[path];
            if (!asset) asset = loader(path);
            if (asset) result = {projectm::Texture::image, 0, asset->texture, asset->width, asset->height};
            return result;
        }, layers.randoms, log);
        return known && begin(stage, Kind::projectm);
    }
    bool churnLayer(int stage, const char* text) {
        auto& own = churn.stages[stage];
        if (!own.describe(stage, text, log)) return false;
        for (const auto& name : own.images) {
            const auto path = directories.exact(name);
            if (path.empty() || !loader) continue;
            auto& asset = images[path];
            if (!asset) asset = loader(path);
            if (!asset) continue;
            churn.sources[name] = asset->texture;
            churn.sizes[name] = size(*asset);
        }
        return begin(stage, Kind::butterchurn);
    }
    bool begin(int stage, Kind kind, const char* text = "") {
        kinds[stage] = kind;
        waiting[stage] = true;
        if (asking) return true;
        switch (kind) {
        case Kind::original: passes[stage].start(stage, text); break;
        case Kind::projectm: layers.stages[stage].start(stage); break;
        case Kind::butterchurn: churn.stages[stage].start(stage); break;
        }
        return later || finish(stage);
    }
    /// Compiles what a preset wanted while it only asked for the images. The preset itself is ready, so nothing reads it a second time.
    void begin() {
        asking = false;
        later = true;
        for (int stage : {MD_WARP, MD_COMP}) if (waiting[stage]) begin(stage, kinds[stage], std::exchange(asked[stage], {}).c_str());
    }
    /// Waits for the shaders. false: one of them does not compile.
    bool finish() {
        const bool warp = finish(MD_WARP), comp = finish(MD_COMP);
        return warp && comp;
    }
    bool finish(int stage) {
        if (!std::exchange(waiting[stage], false)) return true;
        switch (kinds[stage]) {
        case Kind::original: return passes[stage].finish(log);
        case Kind::projectm: return layers.stages[stage].finish(log);
        case Kind::butterchurn: return churn.stages[stage].finish(log);
        }
        return true;
    }
    uint64_t texture(int stage, int slot, const char* name) {
        auto path = directories.resolve(name);
        if (path.empty() || !loader) return 0;
        auto& asset = images[path];
        if (!asset) asset = loader(path);
        if (!asset) return 0;
        passes[stage].assets[slot] = asset;
        return (uint64_t(asset->width) << 32) | asset->height;
    }
};

class GPU {
    GLuint shaderGeometry = 0, shaderBlur = 0, ownGeometry = 0, ownLines = 0;
    GLuint samplers[5]{}, vaos[3]{}, buffers[4]{};
    /// The indices of a mesh, by the stage and the number of vertices.
    struct Mesh { GLuint buffer = 0; int count = 0; fixed::Mesh own; };
    std::map<std::pair<int, int>, Mesh> meshes;
    std::map<int, Program> composites;
    std::array<ImagePtr, 9> images{};
    std::array<ImagePtr, 3> temp{};
    ImagePtr target, title;
    ImagePtr frame, meter, history[2], level[2];
    GLuint meterPixel = 0, levelPixel = 0, limitPixel = 0, mixPixel = 0;
    /// The pictures of the last two steps, when the display is faster than the effect.
    ImagePtr steps[2];
    GLint mipLocation = -1, stepLocation = -1, firstLocation = -1;
    double last = 0;
    bool limit = false, first = true;
    int width = 0, height = 0;
    struct GeometryUniforms {
        GLint params, steps, center, textured, triangles, flat, additive, repeats;
        explicit GeometryUniforms(GLuint id = 0) {
            const auto at = [id](const char* name) { return id ? glGetUniformLocation(id, name) : -1; };
            params = at("params"); steps = at("frame"); center = at("center"); textured = at("textured");
            triangles = at("triangles"); flat = at("md_flat"); additive = at("md_additive"); repeats = at("md_repeats");
        }
    } geometryUniforms, ownGeometryUniforms, ownLinesUniforms;
    GLint blurParams = -1, blurEdge = -1, blurOffset = -1, blurScale = -1, blurWeight = -1, blurTaps = -1;
    int unitsUsed = 0;
    fixed::Tables tables;
    fixed::Planes shapes;
    fixed::Lines lines;
    fixed::Quad blurQuad;
    struct Vertex { float values[MD_GEOMETRY_STRIDE / 4]; };

    static ImagePtr surface(int w, int h, bool mips) {
        auto image = std::make_shared<Image>();
        image->initialize(w, h, nullptr, 1, mips);
        return image;
    }
    void resetLimit() {
        frame.reset();
        meter.reset();
        for (auto& i : history) i.reset();
        for (auto& i : level) i.reset();
        first = true;
    }
    /// Shows the bound picture. Its first row is the top one, but that of a window is the bottom one.
    void present() {
        const auto from = frameSize(), to = window.w ? window : from;
        glBindFramebuffer(GL_DRAW_FRAMEBUFFER,0);
        glBlitFramebuffer(0,0,from.w,from.h,0,to.h,to.w,0,GL_COLOR_BUFFER_BIT,from.w == to.w && from.h == to.h ? GL_NEAREST : GL_LINEAR);
        glBindFramebuffer(GL_FRAMEBUFFER,0);
    }
    Dimensions window{};
    /// The size of the composite. That of the original is always the size of its frames.
    Dimensions frameSize() const { return window.w && !fixed::enabled() ? window : Dimensions{width, height}; }
    void applyLimit(double now) {
        glBindVertexArray(vaos[2]);
        if (meter) {
            meter->replace();
            glUseProgram(meterPixel);
            frame->bind(0,samplers[4]);
            glDrawArrays(GL_TRIANGLES,0,3);
        }
        const auto& average = meter ? meter : frame;
        level[1]->replace();
        average->mips();
        glUseProgram(levelPixel);
        glUniform1i(mipLocation,int(std::log2(std::max(average->width,average->height))));
        glUniform1f(stepLocation,.8f * float(std::clamp(now-last,0.,.1)));
        glUniform1i(firstLocation,first);
        average->bind(0,samplers[3]);
        level[0]->bind(1,samplers[3]);
        glDrawArrays(GL_TRIANGLES,0,3);

        // A window framebuffer can't be one attachment in a user FBO.
        // Draw into the next history image, then present with one blit.
        history[1]->replace();
        glUseProgram(limitPixel);
        if (meter) frame->bind(0,samplers[3]);
        history[0]->bind(1,samplers[3]);
        level[1]->bind(2,samplers[3]);
        glDrawArrays(GL_TRIANGLES,0,3);
        unitsUsed = 3;
        unbind();
        present();
        std::swap(history[0],history[1]);
        std::swap(level[0],level[1]);
        last = now;
        first = false;
    }
    bool singleLevel = false;
    void resize(int w, int h) {
        singleLevel = fastFeedback;
        resetLimit();
        // MilkDrop's frames have one level. Minified reads take single texels.
        auto next = surface(w, h, false);
        auto prev = surface(w, h, false);
        if (target) {
            glBindFramebuffer(GL_READ_FRAMEBUFFER, target->fbo);
            glBindFramebuffer(GL_DRAW_FRAMEBUFFER, prev->fbo);
            glBlitFramebuffer(0, 0, width, height, 0, 0, w, h, GL_COLOR_BUFFER_BIT, GL_LINEAR);
            glBindFramebuffer(GL_FRAMEBUFFER, 0);
        }
        images[0] = std::move(prev);
        target = std::move(next);
        for (int i = 0; i < 3; ++i) {
            auto a = blurSize(w, h, i, true), b = blurSize(w, h, i, false);
            temp[i] = surface(a.w, a.h, false);
            images[i + 1] = surface(b.w, b.h, false);
        }
        width = w;
        height = h;
    }
    void unbind() {
        for (int i = 0; i < unitsUsed; ++i) {
            glActiveTexture(GL_TEXTURE0 + i);
            glBindTexture(GL_TEXTURE_2D, 0);
            glBindTexture(GL_TEXTURE_3D, 0);
            glBindSampler(i, 0);
        }
        glActiveTexture(GL_TEXTURE0);
        unitsUsed = 0;
    }
    void layout(GLuint array, GLuint id, int stride, std::initializer_list<std::pair<int, int>> attributes) {
        glBindVertexArray(array);
        glBindBuffer(GL_ARRAY_BUFFER, id);
        int index = 0;
        for (auto [count, offset] : attributes) {
            glEnableVertexAttribArray(index);
            glVertexAttribPointer(index++, count, GL_FLOAT, GL_FALSE, stride,
                                  reinterpret_cast<const void*>(static_cast<intptr_t>(offset)));
        }
        glBindVertexArray(0);
    }
public:
    GPU() = default;
    /// Weak processors of projectors and phones get a mesh with fewer cells in the profile `performance`. The others have that of the original.
    static bool coarse() {
#ifdef __ANDROID__
        return !fixed::enabled() && !fixed::keepsOrder();
#else
        return false;
#endif
    }
    GPU(const GPU&) = delete;
    GPU& operator=(const GPU&) = delete;
    ~GPU() {
        glDeleteSamplers(5, samplers);
        glDeleteVertexArrays(3, vaos);
        glDeleteBuffers(4, buffers);
        for (const auto& [key, mesh] : meshes) glDeleteBuffers(1, &mesh.buffer);
        if (shaderGeometry) glDeleteProgram(shaderGeometry);
        if (shaderBlur) glDeleteProgram(shaderBlur);
        if (ownGeometry) glDeleteProgram(ownGeometry);
        if (ownLines) glDeleteProgram(ownLines);
        if (meterPixel) glDeleteProgram(meterPixel);
        if (levelPixel) glDeleteProgram(levelPixel);
        if (limitPixel) glDeleteProgram(limitPixel);
        if (mixPixel) glDeleteProgram(mixPixel);
    }

    void initialize() {
        if (fixed::enabled()) tables.initialize();
        shaderGeometry = link((std::string(meshVersion) + placeVS + geometryVS).c_str(), geometryFS);
        const auto units = [](GLuint id, std::initializer_list<const char*> names) {
            glUseProgram(id);
            int unit = 0;
            for (const char* name : names) glUniform1i(glGetUniformLocation(id, name), unit++);
        };
        if (fixed::enabled()) {
            shaderBlur = link(fixed::cornersVS, fixed::blur(blurFS).c_str());
            units(shaderBlur, {"source", "md_curves", "md_squares", "md_moving"});
            ownGeometry = link((std::string(meshVersion) + "#define MD_PLANES\n" + placeVS + geometryVS).c_str(), fixed::geometry().c_str());
            units(ownGeometry, {"image", "md_curves", "md_squares", "md_moving"});
            ownGeometryUniforms = GeometryUniforms(ownGeometry);
            ownLines = link(fixed::linesVS, fixed::geometry().c_str());
            units(ownLines, {"image", "md_curves", "md_squares", "md_moving"});
            ownLinesUniforms = GeometryUniforms(ownLines);
        } else {
            shaderBlur = link(blurVS, blurFS);
        }
        meterPixel = link(quadVS, meterFS);
        levelPixel = link(quadVS, levelFS);
        limitPixel = link(quadVS, limitFS);
        mipLocation = glGetUniformLocation(levelPixel,"mipLevel");
        stepLocation = glGetUniformLocation(levelPixel,"stepSize");
        firstLocation = glGetUniformLocation(levelPixel,"first");
        for (auto shader : {levelPixel,limitPixel}) {
            glUseProgram(shader);
            glUniform1i(glGetUniformLocation(shader,"image"),0);
            glUniform1i(glGetUniformLocation(shader,"previous"),1);
        }
        glUniform1i(glGetUniformLocation(limitPixel,"level"),2);
        glUseProgram(0);
        geometryUniforms = GeometryUniforms(shaderGeometry);
        blurParams = glGetUniformLocation(shaderBlur, "params");
        blurEdge = glGetUniformLocation(shaderBlur, "edge");
        blurScale = glGetUniformLocation(shaderBlur, "scale");
        blurWeight = glGetUniformLocation(shaderBlur, "weights");
        blurTaps = glGetUniformLocation(shaderBlur, "taps");
        blurOffset = glGetUniformLocation(shaderBlur, "shift");
        glGenSamplers(5, samplers);
        for (int i = 0; i < 5; ++i) {
            GLint address = (i & 1) || i == 4 ? GL_CLAMP_TO_EDGE : GL_REPEAT;
            for (GLenum axis : {GL_TEXTURE_WRAP_S, GL_TEXTURE_WRAP_T, GL_TEXTURE_WRAP_R})
                glSamplerParameteri(samplers[i], axis, address);
            glSamplerParameteri(samplers[i], GL_TEXTURE_MIN_FILTER, i == 4 ? GL_LINEAR : i < 2 ? GL_LINEAR_MIPMAP_LINEAR : GL_NEAREST_MIPMAP_NEAREST);
            glSamplerParameteri(samplers[i], GL_TEXTURE_MAG_FILTER, i < 2 || i == 4 ? GL_LINEAR : GL_NEAREST);
        }
        glGenBuffers(4, buffers);
        glGenVertexArrays(3, vaos);
        layout(vaos[0], buffers[0], MD_MESH_STRIDE, {{2, 0}, {2, 8}, {2, 16}, {4, 32}, {2, 24}});
        layout(vaos[1], buffers[1], MD_GEOMETRY_STRIDE, {{2, 0}, {2, 8}, {4, 16}});
        glBindVertexArray(vaos[1]);
        glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, buffers[3]);
        glBindVertexArray(0);
    }
    void indices(int stage, const uint32_t* data, int count) {
        auto& mesh = meshes[{stage, static_cast<int>(*std::max_element(data, data + count)) + 1}];
        if (!mesh.buffer) glGenBuffers(1, &mesh.buffer);
        glBindVertexArray(vaos[0]);
        glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, mesh.buffer);
        glBufferData(GL_ELEMENT_ARRAY_BUFFER, count * sizeof(uint32_t), data, GL_STATIC_DRAW);
        mesh.count = count;
        if (fixed::enabled()) mesh.own.setIndices(data, count);
        glBindVertexArray(0);
    }
    void setTitle(const uint8_t* bytes,int w,int h) {
        title.reset();
        if (bytes) {
            title = std::make_shared<Image>();
            title->initialize(w,h,bytes,1,false);
        }
    }
    void noise(int slot, const uint8_t* pixels, int size, int depth) {
        images[slot] = std::make_shared<Image>();
        images[slot]->initialize(size, size, pixels, depth, depth == 1, true);
    }
    void limitBrightness(bool enabled) {
        limit = enabled;
        if (!limit && level[0]) resetLimit();
    }
    /// The picture that the next frame warps, or null before the first one.
    const Image* feedback() const { return target.get(); }
    bool fastFeedback = false, direct = false;
    /// The size of the window when it is not that of the frames, or 0. The composite then has the size of the window, except in the exact
    /// profile, which stretches its picture.
    void setWindow(int w, int h) {
        if (window.w == w && window.h == h) return;
        window = {w, h};
        resetLimit();
        for (auto& step : steps) step.reset();
    }
    void beginClassic(int w, int h) {
        limitBrightness(false);
        direct = true;
        glDisable(GL_CULL_FACE);
        glDisable(GL_DEPTH_TEST);
        glDisable(GL_SCISSOR_TEST);
        glBindFramebuffer(GL_FRAMEBUFFER, 0);
        glViewport(0, 0, w, h);
        glClearColor(0, 0, 0, 1);
        glClear(GL_COLOR_BUFFER_BIT);
        glBlendEquation(GL_FUNC_ADD);
    }
    void begin(int w, int h) {
        glDisable(GL_CULL_FACE);
        glDisable(GL_DEPTH_TEST);
        glDisable(GL_SCISSOR_TEST);
        glDisable(GL_DITHER);
        glColorMask(GL_TRUE, GL_TRUE, GL_TRUE, GL_TRUE);
        if (w != width || h != height || singleLevel != fastFeedback) resize(w, h);
        else std::swap(images[0], target);
        clear();
        glBlendEquation(GL_FUNC_ADD);
    }
    void clear() {
        target->drawTo();
        // The alpha of a frame is always 1, as in the original's X8R8G8B8 textures; no blending below changes it.
        glClearColor(0, 0, 0, 1);
        glClear(GL_COLOR_BUFFER_BIT);
    }
    // The default composite for a frame that needs more of it than its preset: a blend mixes the values of two.
    const Program& composite(const Program& own, int parts) {
        auto& made = composites[parts];
        if (!made.id && !made.compile(MD_COMP, Program::withParts(own.fixed, parts).c_str())) fail("The composite does not compile");
        return made;
    }
    /// `rest`: alpha is the share of the picture that stays.
    void mesh(const Programs& shaders, int stage, bool rest, bool wrap, bool last, const float* vertices, int count, const void* uniforms) {
        const auto known = meshes.find({stage, count});
        if (known == meshes.end()) fail("A mesh without indices");
        const auto& own = shaders.passes[stage];
        const int parts = own.fixed.empty() ? 0 : Program::partsOf(uniforms);
        const auto& pass = parts & ~own.parts ? composite(own, parts | own.parts) : own.forMesh(vertices, count, fixed::enabled() || shaders.directories.referenceMode);
        glUseProgram(pass.id);
        const auto size = stage == MD_COMP ? frameSize() : Dimensions{width, height};
        glUniform2f(pass.center, .5f * size.w, .5f * size.h);
        if (pass.corners >= 0) {
            float colors[64];
            std::memcpy(colors, static_cast<const char*>(uniforms) + MD_USER_TEXSIZE_OFFSET, sizeof(colors));
            glUniform4fv(pass.corners, 16, colors);
        }
        const bool hues = !pass.fixed.empty() && (pass.parts & 2);
        if (fixed::enabled()) {
            float colors[64];
            std::memcpy(colors, static_cast<const char*>(uniforms) + MD_USER_TEXSIZE_OFFSET, sizeof(colors));
            known->second.own.update(vertices, count, width, height, hues ? colors : nullptr);
        }
        int unit = 0;
        for (auto [slot, mode] : pass.units) {
            const auto& image = (stage == MD_COMP && slot == 0 && !last) ? target :
                (slot < 9 ? images[slot] : own.assets[slot]);
            const auto sampler = samplers[mode == 0 ? (wrap ? 0 : 1) : mode - 1];
            (image ? image : images[4])->bind(unit++, sampler);
        }
        unitsUsed = std::max(unitsUsed, unit);
        if (fixed::enabled() && fixed::fetch() != fixed::Fetch::none) glDisable(GL_BLEND);
        else glEnable(GL_BLEND);
        glBlendFuncSeparate(rest ? GL_ONE_MINUS_SRC_ALPHA : GL_SRC_ALPHA, rest ? GL_SRC_ALPHA : GL_ONE_MINUS_SRC_ALPHA, GL_ZERO, GL_ONE);
        glBindBuffer(GL_UNIFORM_BUFFER, buffers[2]);
        glBufferData(GL_UNIFORM_BUFFER, MD_UNIFORM_BYTES, uniforms, GL_STREAM_DRAW);
        glBindBufferBase(GL_UNIFORM_BUFFER, 0, buffers[2]);
        if (fixed::enabled()) {
            const auto& own = known->second.own;
            glUniform1i(pass.repeats, wrap);
            glUniform1i(pass.rest, rest);
            tables.bind(unit);
            own.moving.bind(unit + 2);
            own.still.bind(unit + 3);
            if (hues) own.hues.bind(unit + 4);
            unitsUsed = std::max(unitsUsed, unit + 5);
            glBindVertexArray(own.array);
            glDrawArrays(GL_TRIANGLES, 0, own.count());
            return;
        }
        glBindVertexArray(vaos[0]);
        glBindBuffer(GL_ARRAY_BUFFER, buffers[0]);
        glBufferData(GL_ARRAY_BUFFER, count * MD_MESH_STRIDE, vertices, GL_STREAM_DRAW);
        glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, known->second.buffer);
        glDrawElements(GL_TRIANGLES, known->second.count, GL_UNSIGNED_INT, nullptr);
    }
    void blur(int level, float scale, float bias, float edge) {
        unbind();
        glDisable(GL_BLEND);
        glUseProgram(shaderBlur);
        glBindVertexArray(vaos[2]);
        // MilkDrop blurs the last frame, not the one the warp just drew.
        const auto& source = images[level];
        temp[level]->replace();
        source->bind(0, samplers[4]);
        auto weights = [this](const BlurWeights& b) {
            glUniform1f(blurScale, b.scale);
            glUniform4fv(blurWeight, 1, b.weights);
            glUniform4fv(blurTaps, 1, b.weights + 4);
        };
        const auto draw = [this](const Image& into, const BlurShift& s) {
            if (!fixed::enabled()) {
                glDrawArrays(GL_TRIANGLE_STRIP, 0, 4);
                return;
            }
            // The planes of the last draw may still be bound, and the upload uses unit 0.
            GLint image = 0;
            glActiveTexture(GL_TEXTURE0);
            glGetIntegerv(GL_TEXTURE_BINDING_2D, &image);
            blurQuad.update(into.width, into.height, s.edgeX, s.edgeY);
            glBindTexture(GL_TEXTURE_2D, image);
            tables.bind(1);
            blurQuad.planes.bind(3);
            glDrawArrays(GL_TRIANGLES, 0, 6);
        };
        auto shift = blurShift(source->width, source->height, temp[level]->width, temp[level]->height, true);
        glUniform4f(blurOffset, shift.x, shift.y, shift.edgeX, shift.edgeY);
        glUniform4f(blurParams, 1.f / source->width, 0, scale, bias);
        weights(blurWeights[0]);
        glUniform1f(blurEdge, 0);
        draw(*temp[level], shift);
        images[level + 1]->replace();
        temp[level]->bind(0, samplers[4]);
        shift = blurShift(temp[level]->width, temp[level]->height, images[level + 1]->width, images[level + 1]->height, false);
        glUniform4f(blurOffset, shift.x, shift.y, shift.edgeX, shift.edgeY);
        glUniform4f(blurParams, 0, 1.f / temp[level]->height, 0, 0);
        weights(blurWeights[1]);
        glUniform1f(blurEdge, edge);
        draw(*images[level + 1], shift);
        unitsUsed = fixed::enabled() ? 4 : 1;
    }
    // The untextured draws bind the target as their unused input while the
    // last frame is the render target.
    void vectors(const Corners& corners, const MDDraw* draws, int n) {
        std::swap(images[0], target);
        geometry(corners, draws, n);
        std::swap(images[0], target);
        unbind();
        clear();
    }
    void geometry(const Corners& corners, const MDDraw* draws, int n, bool classic = false, bool text = false) {
        if (!corners.count || !n) return;
        if (corners.indexCount && fixed::enabled() && !classic) {
            // The exact profile finds a triangle by the number of its first vertex.
            spread.assign(corners, draws, n);
            return drawn({spread.vertices.data(), int(spread.vertices.size())}, spread.draws.data(), n, classic, text);
        }
        drawn(corners, draws, n, classic, text);
    }
    /// The offset of a draw. The original moves the vertices of a thick line to the right, down and back to the left.
    struct Place { float x, y, back; };
    Place place(const MDDraw& d) const {
        const auto step = [](float offset, int size) { return std::round((offset * size - 1) / 2) * (2.f / size); };
        const float x = step(d.offsetX, target->width), y = step(d.offsetY, target->height), back = !x && y ? 2.f / target->width : 0;
        return {x + back, y, back};
    }
    /// The same draws without shared corners.
    struct Spread {
        std::vector<Vertex> vertices;
        std::vector<MDDraw> draws;
        void assign(const Corners& corners, const MDDraw* from, int n) {
            const auto* v = static_cast<const Vertex*>(corners.vertices);
            vertices.assign(v, v + corners.count);
            for (int i = 0; i < corners.indexCount; ++i) vertices.push_back(v[corners.indices[i]]);
            draws.assign(from, from + n);
            for (auto& d : draws) if (d.primitive == MD_FAN) {
                d.primitive = MD_TRIANGLE;
                d.first += corners.count;
            }
        }
    } spread;
    void drawn(const Corners& corners, const MDDraw* draws, int n, bool classic, bool text) {
        const auto [vertices, count, indices, indexCount] = corners;
        unbind();
        if (!classic) target->drawTo();
        const bool shifted = !classic && !text, own = shifted && fixed::enabled(), fetches = own && fixed::fetch() != fixed::Fetch::none;
        const auto place = [&](const MDDraw& d) { return shifted ? this->place(d) : Place{d.offsetX, d.offsetY, 0}; };
        if (own) planes(static_cast<const float*>(vertices), draws, n, place);
        if (fetches) glDisable(GL_BLEND);
        else glEnable(GL_BLEND);
        glUseProgram(own ? ownGeometry : shaderGeometry);
        glBindVertexArray(vaos[1]);
        glBindBuffer(GL_ARRAY_BUFFER, buffers[1]);
        glBufferData(GL_ARRAY_BUFFER, count * MD_GEOMETRY_STRIDE, vertices, GL_STREAM_DRAW);
        if (indexCount) glBufferData(GL_ELEMENT_ARRAY_BUFFER, indexCount * sizeof(uint32_t), indices, GL_STREAM_DRAW);
        static constexpr GLenum modes[] = { GL_POINTS, GL_LINES, GL_LINE_STRIP, GL_TRIANGLES, GL_TRIANGLES };
        (text ? title : (classic ? images[4] : images[0]))->bind(0, samplers[0]);
        unitsUsed = 1;
        if (own) {
            tables.bind(1);
            shapes.bind(3);
            unitsUsed = 4;
        }
        int first = 0, pixel = 0;
        for (int i = 0; i < n; ++i) {
            const auto& d = draws[i];
            const auto p = place(d);
            const bool triangles = modes[d.primitive] == GL_TRIANGLES;
            // Lines are points at the centers of their pixels, since GPUs do not agree on the pixels and values of a line.
            const bool line = own && !triangles && modes[d.primitive] != GL_POINTS;
            const auto& at = line ? ownLinesUniforms : own ? ownGeometryUniforms : geometryUniforms;
            if (own) glUseProgram(line ? ownLines : ownGeometry);
            glUniform4f(at.params, p.x, p.y, d.pointSize, classic && direct ? -1.f : 1.f);
            glUniform2f(at.steps, shifted ? 1.f : 0, p.back);
            // The classic modes draw to the screen, also before the first preset has made a target.
            if (shifted) glUniform2f(at.center, .5f * target->width, .5f * target->height);
            glUniform1i(at.textured, d.sampling != MD_PLAIN);
            if (own) {
                glUniform1i(at.flat, triangles || line);
                glUniform2i(at.triangles, d.first, first);
                glUniform1i(at.additive, d.additive);
                glUniform1i(at.repeats, d.sampling != MD_CLAMP);
                if (triangles) first += d.count / 3;
                if (line) first += segments(d);
            }
            if (d.sampling != MD_PLAIN) glBindSampler(0, samplers[d.sampling == MD_CLAMP ? 1 : 0]);
            glBlendFuncSeparate(GL_SRC_ALPHA, d.additive ? GL_ONE : GL_ONE_MINUS_SRC_ALPHA, GL_ZERO, GL_ONE);
            if (line) {
                glBindVertexArray(lines.array);
                if (linePixels[i]) glDrawArrays(GL_POINTS, pixel, linePixels[i]);
                pixel += linePixels[i];
            } else {
                if (own) glBindVertexArray(vaos[1]);
                const auto from = reinterpret_cast<const void*>(d.first * sizeof(uint32_t));
                // Not glDrawRangeElements: with it a Mali-G31 runs out of memory and leaves the draw out.
                if (d.primitive == MD_FAN) glDrawElements(GL_TRIANGLES, d.count, GL_UNSIGNED_INT, from);
                else glDrawArrays(modes[d.primitive], d.first, d.count);
            }
        }
        if (own && fixed::farCorners) fixed::farCorners(false);
    }
    /// The number of lines of a draw.
    static int segments(const MDDraw& d) { return d.primitive == 1 ? d.count / 2 : d.primitive == 2 ? std::max(d.count - 1, 0) : 0; }
    std::vector<int> linePixels;
    /// The values of the triangles and lines of these draws, and the pixels of the lines, see GLESFixed.hpp.
    /// A vertex has a place, uv and a color.
    template<class Mover> void planes(const float* vertices, const MDDraw* draws, int n, const Mover& moves) {
        int count = 0;
        for (int i = 0; i < n; ++i) count += draws[i].primitive == 3 ? draws[i].count / 3 : segments(draws[i]);
        shapes.resize(std::max(count, 1));
        lines.pixels.clear();
        linePixels.assign(n, 0);
        int at = 0;
        bool isFar = false;
        const auto outside = [&isFar](int64_t place, int size) { isFar |= place < -fixed::reach * 256 || place > (size + fixed::reach) * 256; };
        for (int i = 0; i < n; ++i) {
            const auto& d = draws[i];
            const auto move = moves(d);
            const auto vertex = [&](int k) { return vertices + (d.first + k) * (MD_GEOMETRY_STRIDE / 4); };
            const auto place = [&](const float* v, auto pixel) {
                const volatile float x = v[0] + move.x, y = v[1] + move.y;
                const volatile float back = x - move.back;
                return gpu::Triangle::PlaceOf<decltype(pixel(0.f, 0.f))>{{pixel(back, .5f * target->width), pixel(y, .5f * target->height)}};
            };
            if (d.primitive == 3) {
                for (int k = 0; k + 2 < d.count; k += 3, ++at) {
                    const float* v[] = {vertex(k), vertex(k + 1), vertex(k + 2)};
                    const decltype(place(v[0], fixed::placed)) places[] = {place(v[0], fixed::placed), place(v[1], fixed::placed), place(v[2], fixed::placed)};
                    for (const auto& p : places) {
                        outside(p.v[0], target->width);
                        outside(p.v[1], target->height);
                    }
                    const gpu::Triangle triangle({places[0], places[1], places[2]}, target->width, target->height);
                    for (int c = 2; c < 8; ++c) shapes.set(at, c - 2, triangle, v[0][c], v[1][c], v[2][c]);
                }
                continue;
            }
            const size_t before = lines.pixels.size();
            for (int k = 0; k < segments(d); ++k, ++at) {
                const float* v[] = {vertex(d.primitive == 1 ? k * 2 : k), vertex(d.primitive == 1 ? k * 2 + 1 : k + 1)};
                const auto a = place(v[0], fixed::linePlace), b = place(v[1], fixed::linePlace);
                // A place at infinity draws no line.
                if (!std::isfinite(a.v[0]) || !std::isfinite(a.v[1]) || !std::isfinite(b.v[0]) || !std::isfinite(b.v[1])) continue;
                const size_t start = lines.pixels.size();
                gpu::Line::pixels(a, b, target->width, target->height, [&](int x, int y) { lines.pixels.push_back({x, y, at}); });
                if (lines.pixels.size() == start) continue;
                const gpu::Line line(a, b, target->width, target->height);
                for (int c = 2; c < 8; ++c) shapes.set(at, c - 2, line, v[0][c], v[1][c]);
            }
            linePixels[i] = int(lines.pixels.size() - before);
        }
        shapes.upload();
        if (fixed::farCorners) fixed::farCorners(isFar);
        if (!lines.pixels.empty()) lines.upload();
    }
    std::unique_ptr<projectm::Painter> painter;
    std::unique_ptr<butterchurn::Painter> churnPainter;
    std::unique_ptr<butterchurn::Canvas> churnCanvas;
    std::unique_ptr<projectm::Presenter> presenters[2];  // of butterchurn's mode and of projectM's
    GLuint newer = 0;  // the picture of the new preset, until the old one's comes
    /// A frame in projectM's mode (GLESProjectM.hpp) or in butterchurn's (GLESButterchurn.hpp).
    void layers(Programs& shaders, Programs* old, const MDLayers& picture, int w, int h, bool mixed) {
        GLuint result = 0;
        if (picture.mode == MD_MODE_BUTTERCHURN) {
            if (!churnPainter) churnPainter = std::make_unique<butterchurn::Painter>(shaders.directories.referenceMode);
            if (!churnCanvas) churnCanvas = std::make_unique<butterchurn::Canvas>();
            result = churnPainter->draw(*churnCanvas, shaders.churn, old ? &old->churn : nullptr, picture, w, h);
        } else {
            if (!painter) painter = std::make_unique<projectm::Painter>(shaders.directories.referenceMode);
            if (!shaders.canvas) shaders.canvas = std::make_shared<projectm::Canvas>();
            result = painter->draw(*shaders.canvas, shaders.layers, picture, w, h, shaders.before.get()).texture;
            shaders.before.reset();
        }
        if (picture.effect && !picture.old) {
            newer = result;
            return;
        }
        auto& presenter = presenters[picture.mode == MD_MODE_PROJECTM];
        if (!presenter) presenter = std::make_unique<projectm::Presenter>(picture.mode == MD_MODE_PROJECTM);
        if (w != width || h != height || singleLevel != fastFeedback) resize(w, h);
        compose(mixed);
        if (picture.effect) presenter->draw(result, newer, picture);
        else presenter->draw(result);
    }
    /// Whether a display can be faster than the effect. Projectors never show more pictures than steps.
    static inline bool mixes = false;
    void makeFrame() {
        if (limit ? !level[0] : !frame) {
            const auto [w, h] = frameSize();
            frame = surface(w,h,limit && !singleLevel);
            if (limit) {
                if (singleLevel) meter = surface((w+3)/4,(h+3)/4,true);
                for (auto& i : history) i = surface(w,h,false);
                for (auto& i : level) i = surface(1,1,false);
            }
        }
    }
    void compose(bool mixed) {
        unbind();
        direct = false;
        makeFrame();
        if (mixed) {
            std::swap(steps[0], steps[1]);
            if (!steps[0]) steps[0] = surface(frame->width,frame->height,false);
        } else for (auto& i : steps) i.reset();
        // In a window the rows go the other way, and the GPU would round the places of the picture differently.
        (mixed ? steps[0] : frame)->drawTo();
        glClearColor(0, 0, 0, 1);
        glClear(GL_COLOR_BUFFER_BIT);
    }
    void mixSteps(float phase) {
        makeFrame();  // a change of `limit` drops it, and no step may be due
        glBindVertexArray(vaos[2]);
        frame->replace();
        if (!mixPixel) {
            mixPixel = link(quadVS, mixFS);
            glUseProgram(mixPixel);
            glUniform1i(glGetUniformLocation(mixPixel, "image"), 0);
            glUniform1i(glGetUniformLocation(mixPixel, "previous"), 1);
        }
        glUseProgram(mixPixel);
        glUniform1f(glGetUniformLocation(mixPixel, "phase"), phase);
        steps[0]->bind(0, samplers[3]);
        (steps[1] ? steps[1] : steps[0])->bind(1, samplers[3]);
        unitsUsed = 2;
        glDrawArrays(GL_TRIANGLES, 0, 3);
        unbind();
    }
    /// Shows the last picture once more. false: there is none.
    bool repeat() {
        const auto& last = limit ? history[0] : frame;
        if (!last || direct) return false;
        // Browsers empty a canvas that they showed before the first draw on it, and do not count a copy as one.
        glBindFramebuffer(GL_FRAMEBUFFER, 0);
        glClearColor(0, 0, 0, 1);
        glClear(GL_COLOR_BUFFER_BIT);
        glBindFramebuffer(GL_READ_FRAMEBUFFER, last->fbo);
        present();
        return true;
    }
    void finish(double now, double phase = 1) {
        unbind();
        glDisable(GL_BLEND);
        if (steps[0] && !direct) mixSteps(float(phase));
        if (limit) applyLimit(now);
        else if (!direct) {
            glBindFramebuffer(GL_READ_FRAMEBUFFER,frame->fbo);
            present();
        }
        glUseProgram(0);
        glBindVertexArray(0);
    }
};
using Engine = Scene<GPU, Programs>;
using Compiled = Preset<Programs>;
}
