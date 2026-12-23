#pragma once
#include "Scene.hpp"
#include "GLESBrightness.hpp"
#include <GLES3/gl3.h>
#include <cmath>
#include <cstring>
#include <functional>
#include <optional>

namespace milk::gles {
inline GLuint link(const char* vertex, const char* fragment) {
    auto compile = [](GLenum type, const char* source) {
        auto object = glCreateShader(type);
        glShaderSource(object, 1, &source, nullptr);
        glCompileShader(object);
        GLint ok = 0;
        glGetShaderiv(object, GL_COMPILE_STATUS, &ok);
        if (!ok) {
            char log[2048]{};
            glGetShaderInfoLog(object, sizeof(log), nullptr, log);
            glDeleteShader(object);
            throw std::runtime_error(log);
        }
        return object;
    };
    GLuint vs = compile(GL_VERTEX_SHADER, vertex), fs;
    try { fs = compile(GL_FRAGMENT_SHADER, fragment); }
    catch (...) { glDeleteShader(vs); throw; }
    GLuint program = glCreateProgram();
    glAttachShader(program, vs);
    glAttachShader(program, fs);
    glDeleteShader(vs);
    glDeleteShader(fs);
    glLinkProgram(program);
    GLint ok = 0;
    glGetProgramiv(program, GL_LINK_STATUS, &ok);
    if (!ok) {
        char log[2048]{};
        glGetProgramInfoLog(program, sizeof(log), nullptr, log);
        glDeleteProgram(program);
        throw std::runtime_error(log);
    }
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
    void initialize(int w, int h, const uint8_t* bytes = nullptr, int depth = 1, bool mipmapped = true) {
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
                throw std::runtime_error("Incomplete MilkDrop framebuffer");
            glClearColor(0, 0, 0, 0);
            glClear(GL_COLOR_BUFFER_BIT);
            glBindFramebuffer(GL_FRAMEBUFFER, 0);
        }
        if (mipmapped) glGenerateMipmap(target);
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
};

inline constexpr char meshVS[] = R"(#version 300 es
layout(location=0) in vec2 position;
layout(location=1) in vec2 uv;
layout(location=2) in vec2 original;
layout(location=3) in vec4 color;
uniform float signY;
out vec2 vUV;
out vec2 vOriginal;
out vec4 vColor;
void main() {
    gl_Position = vec4(position.x, signY * position.y, 0., 1.);
    vUV = uv; vOriginal = original; vColor = color;
})";
inline constexpr char geometryVS[] = R"(#version 300 es
layout(location=0) in vec2 position;
layout(location=1) in vec2 uv;
layout(location=2) in vec4 color;
uniform vec4 params;
out vec4 vColor;
out vec2 vUV;
void main() {
    gl_Position = vec4(position + params.xy, 0., 1.);
    gl_Position.y *= params.w;
    vColor = color;
    vUV = uv;
    gl_PointSize = params.z;
})";
inline constexpr char geometryFS[] = R"(#version 300 es
precision highp float;
uniform sampler2D image;
uniform bool textured;
in vec4 vColor;
in vec2 vUV;
out vec4 outputColor;
void main() {
    vec4 c = textured ? texture(image, vUV) * vColor : vColor;
    outputColor = clamp(c, 0., 1.);
})";
inline constexpr char quadVS[] = R"(#version 300 es
out vec2 uv;
void main() {
    uv = vec2((gl_VertexID << 1) & 2, gl_VertexID & 2);
    gl_Position = vec4(uv * 2. - 1., 0., 1.);
})";
inline constexpr char blurFS[] = R"(#version 300 es
precision highp float;
in vec2 uv;
out vec4 outputColor;
uniform highp sampler2D source;
uniform vec4 params;
uniform float edge;
vec3 pairAt(vec2 offset) {
    return texture(source, uv + offset).rgb + texture(source, uv - offset).rgb;
}
void main() {
    vec3 c;
    if (params.x > 0.) {
        const vec4 w = vec4(7.8, 6.4, 3.1, 1.);
        const vec4 d = vec4(7.6/7.8, 2.+5.8/6.4, 4.+2.4/3.1, 6.+.6);
        c = vec3(0.);
        for (int i=0; i<4; ++i) c += w[i] * pairAt(vec2(d[i] * params.x, 0.));
        c = c * (.5/18.3) * params.z + params.w;
    } else {
        c = 14.2 * pairAt(vec2(0., (12.8/14.2) * params.y))
            + 4.1 * pairAt(vec2(0., (2.+2./4.1) * params.y));
        float e = sqrt(max(0., min(min(uv.x, uv.y), 1. - max(uv.x, uv.y))));
        c *= (.5/18.3) * (1. - edge + edge * clamp(5. * e, 0., 1.));
    }
    outputColor = vec4(c, 1.);
})";

using ImagePtr = std::shared_ptr<Image>;
using Loader = std::function<ImagePtr(const fs::path&)>;

struct Program {
    GLuint id = 0;
    struct Binding { int slot, sampler; };
    std::vector<Binding> units;
    std::array<ImagePtr, textureCount> assets{};
    ~Program() { if (id) glDeleteProgram(id); }

    void compile(int stage, const char* source) {
        id = link(meshVS, source);
        glUseProgram(id);
        glUniform1f(glGetUniformLocation(id, "signY"), stage == MD_WARP ? -1.f : 1.f);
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
            if (std::strncmp(key, "md_tex", 6)) throw std::runtime_error("Unexpected sampler");
            char* mode;
            int slot = static_cast<int>(std::strtol(key + 6, &mode, 10));
            if (*mode != '_' || slot < 0 || slot >= textureCount) throw std::runtime_error("Invalid texture slot");
            ++mode;
            int sampler = !std::strcmp(mode, "smain") ? 0 : !std::strcmp(mode, "fw") ? 1 :
                          !std::strcmp(mode, "fc") ? 2 : !std::strcmp(mode, "pw") ? 3 : 4;
            glUniform1i(glGetUniformLocation(id, key), static_cast<GLint>(units.size()));
            units.push_back({slot, sampler});
        }
        glUseProgram(0);
    }
};

struct Programs {
    Program passes[2];
    Textures directories;
    Loader loader;
    std::map<fs::path, ImagePtr> images;
    std::string log;
    explicit Programs(Loader decode) : loader(std::move(decode)) {}
    bool compile(int stage, const char* text) {
        try { passes[stage].compile(stage, text); return true; }
        catch (const std::exception& error) { log = error.what(); return false; }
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
    GLuint shaderGeometry = 0, shaderBlur = 0;
    GLuint samplers[5]{}, vaos[3]{}, buffers[5]{};
    int indexCount[2]{};
    std::array<ImagePtr, 9> images{};
    std::array<ImagePtr, 3> temp{};
    ImagePtr target, title;
    ImagePtr frame, meter, history[2], level[2];
    GLuint meterPixel = 0, levelPixel = 0, limitPixel = 0;
    GLint mipLocation = -1, stepLocation = -1, firstLocation = -1;
    double last = 0;
    bool limit = false, first = true;
    int width = 0, height = 0;
    GLint params = -1, textured = -1, blurParams = -1, blurEdge = -1;
    int unitsUsed = 0;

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
    void applyLimit(double now) {
        glBindVertexArray(vaos[2]);
        if (meter) {
            meter->drawTo();
            glUseProgram(meterPixel);
            frame->bind(0,samplers[4]);
            glDrawArrays(GL_TRIANGLES,0,3);
        }
        const auto& average = meter ? meter : frame;
        level[1]->drawTo();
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
        history[1]->drawTo();
        glUseProgram(limitPixel);
        if (meter) frame->bind(0,samplers[3]);
        history[0]->bind(1,samplers[3]);
        level[1]->bind(2,samplers[3]);
        glDrawArrays(GL_TRIANGLES,0,3);
        unitsUsed = 3;
        unbind();
        glBindFramebuffer(GL_DRAW_FRAMEBUFFER,0);
        glBlitFramebuffer(0,0,width,height,0,0,width,height,GL_COLOR_BUFFER_BIT,GL_NEAREST);
        glBindFramebuffer(GL_FRAMEBUFFER,0);
        std::swap(history[0],history[1]);
        std::swap(level[0],level[1]);
        last = now;
        first = false;
    }
    bool singleLevel = false;
    void resize(int w, int h) {
        singleLevel = fastFeedback;
        resetLimit();
        auto next = surface(w, h, !singleLevel);
        auto prev = surface(w, h, !singleLevel);
        if (target) {
            glBindFramebuffer(GL_READ_FRAMEBUFFER, target->fbo);
            glBindFramebuffer(GL_DRAW_FRAMEBUFFER, prev->fbo);
            glBlitFramebuffer(0, 0, width, height, 0, 0, w, h, GL_COLOR_BUFFER_BIT, GL_LINEAR);
            glBindFramebuffer(GL_FRAMEBUFFER, 0);
            if (!singleLevel) prev->mips();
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
    GPU(const GPU&) = delete;
    GPU& operator=(const GPU&) = delete;
    ~GPU() {
        glDeleteSamplers(5, samplers);
        glDeleteVertexArrays(3, vaos);
        glDeleteBuffers(5, buffers);
        if (shaderGeometry) glDeleteProgram(shaderGeometry);
        if (shaderBlur) glDeleteProgram(shaderBlur);
        if (meterPixel) glDeleteProgram(meterPixel);
        if (levelPixel) glDeleteProgram(levelPixel);
        if (limitPixel) glDeleteProgram(limitPixel);
    }

    void initialize() {
        shaderGeometry = link(geometryVS, geometryFS);
        shaderBlur = link(quadVS, blurFS);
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
        params = glGetUniformLocation(shaderGeometry, "params");
        textured = glGetUniformLocation(shaderGeometry, "textured");
        blurParams = glGetUniformLocation(shaderBlur, "params");
        blurEdge = glGetUniformLocation(shaderBlur, "edge");
        glGenSamplers(5, samplers);
        for (int i = 0; i < 5; ++i) {
            GLint address = (i & 1) || i == 4 ? GL_CLAMP_TO_EDGE : GL_REPEAT;
            for (GLenum axis : {GL_TEXTURE_WRAP_S, GL_TEXTURE_WRAP_T, GL_TEXTURE_WRAP_R})
                glSamplerParameteri(samplers[i], axis, address);
            glSamplerParameteri(samplers[i], GL_TEXTURE_MIN_FILTER, i == 4 ? GL_LINEAR : i < 2 ? GL_LINEAR_MIPMAP_LINEAR : GL_NEAREST_MIPMAP_NEAREST);
            glSamplerParameteri(samplers[i], GL_TEXTURE_MAG_FILTER, i < 2 || i == 4 ? GL_LINEAR : GL_NEAREST);
        }
        glGenBuffers(5, buffers);
        glGenVertexArrays(3, vaos);
        layout(vaos[0], buffers[0], MD_MESH_STRIDE, {{2, 0}, {2, 8}, {2, 16}, {4, 32}});
        layout(vaos[1], buffers[1], MD_GEOMETRY_STRIDE, {{2, 0}, {2, 8}, {4, 16}});
    }
    void indices(int stage, const uint32_t* data, int count) {
        glBindVertexArray(vaos[0]);
        glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, buffers[stage + 3]);
        glBufferData(GL_ELEMENT_ARRAY_BUFFER, count * sizeof(uint32_t), data, GL_STATIC_DRAW);
        indexCount[stage] = count;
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
        images[slot]->initialize(size, size, pixels, depth);
    }
    void limitBrightness(bool enabled) {
        limit = enabled;
        if (!limit && frame) resetLimit();
    }
    bool fastFeedback = false;
    void beginClassic(int w, int h) {
        limitBrightness(false);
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
        target->drawTo();
        glClearColor(0, 0, 0, 0);
        glClear(GL_COLOR_BUFFER_BIT);
        glBlendEquation(GL_FUNC_ADD);
    }
    void mesh(const Programs& shaders, int stage, bool wrap, const float* vertices, int count, const void* uniforms) {
        const auto& pass = shaders.passes[stage];
        glUseProgram(pass.id);
        int unit = 0;
        for (auto [slot, mode] : pass.units) {
            const auto& image = (stage == MD_COMP && slot == 0) ? target :
                (slot < 9 ? images[slot] : pass.assets[slot]);
            const auto sampler = samplers[mode == 0 ? (wrap ? 0 : 1) : mode - 1];
            (image ? image : images[4])->bind(unit++, sampler);
        }
        unitsUsed = std::max(unitsUsed, unit);
        glBindVertexArray(vaos[0]);
        glBindBuffer(GL_ARRAY_BUFFER, buffers[0]);
        glBufferData(GL_ARRAY_BUFFER, count * MD_MESH_STRIDE, vertices, GL_STREAM_DRAW);
        glBindBuffer(GL_UNIFORM_BUFFER, buffers[2]);
        glBufferData(GL_UNIFORM_BUFFER, MD_UNIFORM_BYTES, uniforms, GL_STREAM_DRAW);
        glBindBufferBase(GL_UNIFORM_BUFFER, 0, buffers[2]);
        glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, buffers[stage + 3]);
        glEnable(GL_BLEND);
        glBlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
        glDrawElements(GL_TRIANGLES, indexCount[stage], GL_UNSIGNED_INT, nullptr);
    }
    void blur(int level, float scale, float bias, float edge) {
        unbind();
        glDisable(GL_BLEND);
        glUseProgram(shaderBlur);
        glBindVertexArray(vaos[2]);
        const auto& source = level == 0 ? target : images[level];
        temp[level]->drawTo();
        // Force LOD zero on a pyramid that hasn't been refreshed yet.
        source->bind(0, samplers[4]);
        glUniform4f(blurParams, 1.f / source->width, 0, scale, bias);
        glUniform1f(blurEdge, 0);
        glDrawArrays(GL_TRIANGLES, 0, 3);
        images[level + 1]->drawTo();
        temp[level]->bind(0, samplers[4]);
        glUniform4f(blurParams, 0, 1.f / temp[level]->height, 0, 0);
        glUniform1f(blurEdge, edge);
        glDrawArrays(GL_TRIANGLES, 0, 3);
        unitsUsed = 1;
    }
    void geometry(const void* vertices, int count, const MDDraw* draws, int n, bool classic = false, bool text = false) {
        if (!count || !n) return;
        unbind();
        if (!classic) target->drawTo();
        glEnable(GL_BLEND);
        glUseProgram(shaderGeometry);
        glBindVertexArray(vaos[1]);
        glBindBuffer(GL_ARRAY_BUFFER, buffers[1]);
        glBufferData(GL_ARRAY_BUFFER, count * MD_GEOMETRY_STRIDE, vertices, GL_STREAM_DRAW);
        static constexpr GLenum modes[] = { GL_POINTS, GL_LINES, GL_LINE_STRIP, GL_TRIANGLES };
        (text ? title : (classic ? images[4] : images[0]))->bind(0, samplers[0]);
        unitsUsed = 1;
        for (int i = 0; i < n; ++i) {
            const auto& d = draws[i];
            glUniform4f(params, d.offsetX, d.offsetY, d.pointSize, classic ? -1.f : 1.f);
            glUniform1i(textured, d.sampling != MD_PLAIN);
            if (d.sampling != MD_PLAIN) glBindSampler(0, samplers[d.sampling == MD_CLAMP ? 1 : 0]);
            glBlendFunc(GL_SRC_ALPHA, d.additive ? GL_ONE : GL_ONE_MINUS_SRC_ALPHA);
            glDrawArrays(modes[d.primitive], d.first, d.count);
        }
    }
    void compose() {
        unbind();
        if (limit && !frame) {
            frame = surface(width,height,!singleLevel);
            if (singleLevel) meter = surface((width+3)/4,(height+3)/4,true);
            for (auto& i : history) i = surface(width,height,false);
            for (auto& i : level) i = surface(1,1,false);
        }
        if (limit) frame->drawTo();
        else {
            glBindFramebuffer(GL_FRAMEBUFFER,0);
            glViewport(0,0,width,height);
        }
        if (!singleLevel) target->mips();
        glClearColor(0, 0, 0, 1);
        glClear(GL_COLOR_BUFFER_BIT);
    }
    void finish(double now) {
        unbind();
        glDisable(GL_BLEND);
        if (limit) applyLimit(now);
        glUseProgram(0);
        glBindVertexArray(0);
    }
};
using Engine = Scene<GPU, Programs>;
using Compiled = Preset<Programs>;
}
