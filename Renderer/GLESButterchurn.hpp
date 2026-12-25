#pragma once
#include "Butterchurn.hpp"
#include "GLESProjectM.hpp"

/// The passes of butterchurn on OpenGL ES, in its order: the mesh warps the last picture, the blur reads the result, lines and shapes go over it,
/// and the composite goes to the screen. Its textures have smaller levels that it makes when a picture has become the last one, so a pass that
/// reads the new picture at a smaller size gets the levels of an older one.
namespace milk::gles::butterchurn {
using namespace milk::butterchurn;

// GL_EXT_texture_filter_anisotropic
inline constexpr GLenum anisotropy = 0x84FE, mostAnisotropy = 0x84FF;

inline void filter(GLenum target, GLuint texture, GLint wrap, int most) {
    glActiveTexture(GL_TEXTURE0);
    glBindTexture(target, texture);
    for (const GLenum side : {GL_TEXTURE_WRAP_S, GL_TEXTURE_WRAP_T, GL_TEXTURE_WRAP_R})
        if (side != GL_TEXTURE_WRAP_R || target == GL_TEXTURE_3D) glTexParameteri(target, side, wrap);
    glTexParameteri(target, GL_TEXTURE_MIN_FILTER, GL_LINEAR_MIPMAP_LINEAR);
    glTexParameteri(target, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
    if (most) glTexParameteri(target, anisotropy, most);
}

struct Picture {
    GLuint texture = 0, fbo = 0;
    int width = 0, height = 0;
    Picture() = default;
    Picture(const Picture&) = delete;
    Picture& operator=(const Picture&) = delete;
    ~Picture() { release(); }
    void release() {
        if (fbo) glDeleteFramebuffers(1, &fbo);
        if (texture) glDeleteTextures(1, &texture);
        fbo = texture = 0;
    }
    /// Makes it black, with an alpha of 0.
    void initialize(int w, int h) {
        release();
        width = w;
        height = h;
        glGenTextures(1, &texture);
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, texture);
        glTexStorage2D(GL_TEXTURE_2D, int(std::log2(std::max(w, h))) + 1, GL_RGBA8, w, h);
        glGenFramebuffers(1, &fbo);
        glBindFramebuffer(GL_FRAMEBUFFER, fbo);
        glFramebufferTexture2D(GL_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, texture, 0);
        glClearColor(0, 0, 0, 0);
        glClear(GL_COLOR_BUFFER_BIT);
        glGenerateMipmap(GL_TEXTURE_2D);
    }
    void drawTo() const {
        glBindFramebuffer(GL_FRAMEBUFFER, fbo);
        glViewport(0, 0, width, height);
    }
    void makeLevels() const {
        glActiveTexture(GL_TEXTURE0);
        glBindTexture(GL_TEXTURE_2D, texture);
        glGenerateMipmap(GL_TEXTURE_2D);
    }
    /// How a shader reads it without a sampler. `most`: the anisotropy of the driver, or 0.
    void filter(GLint wrap, int most) const { gles::butterchurn::filter(GL_TEXTURE_2D, texture, wrap, most); }
};

/// The pictures. They stay when the preset changes.
struct Canvas {
    Picture pictures[2], blurs[6], screen;
    std::array<BlurPass, 6> passes;
    /// The picture of the last frame.
    int last = 0;
    void resize(int w, int h, int most) {
        if (screen.width == w && screen.height == h) return;
        for (auto& picture : pictures) picture.initialize(w, h);
        screen.initialize(w, h);
        passes = blurPasses(w, h);
        for (int i = 0; i < 6; ++i) {
            blurs[i].initialize(passes[i].size.w, passes[i].size.h);
            blurs[i].filter(GL_CLAMP_TO_EDGE, most);
        }
        last = 0;
    }
};

inline constexpr char warpVS[] = R"(
precision highp float;
const vec2 halfmad = vec2(0.5);
layout(location=0) in vec2 aPos;
layout(location=1) in vec3 aWarpUv;
out vec2 uv;
out vec2 uv_orig;
out vec4 vColor;
void main(void) {
    gl_Position = vec4(aPos, 0.0, 1.0);
    uv_orig = aPos * halfmad + halfmad;
    uv = aWarpUv.xy;
    vColor = vec4(1.0, 1.0, 1.0, aWarpUv.z);
})";
inline constexpr char compositeVS[] = R"(
const vec2 halfmad = vec2(0.5);
layout(location=0) in vec2 aPos;
layout(location=1) in vec4 aCompColor;
out vec2 vUv;
out vec4 vColor;
void main(void) {
    gl_Position = vec4(aPos, 0.0, 1.0);
    vUv = aPos * halfmad + halfmad;
    vColor = aCompColor;
})";
inline constexpr char blurVS[] = R"(#version 300 es
const vec2 halfmad = vec2(0.5);
layout(location=0) in vec2 aPos;
out vec2 uv;
void main(void) {
    gl_Position = vec4(aPos, 0.0, 1.0);
    uv = aPos * halfmad + halfmad;
})";
inline constexpr char head[] = "#version 300 es\nprecision highp float;\nprecision highp int;\nprecision mediump sampler2D;\nout vec4 fragColor;\n";
inline constexpr char acrossFS[] = R"(
in vec2 uv;
uniform sampler2D uTexture;
uniform vec4 texsize;
uniform float scale;
uniform float bias;
uniform vec4 ws;
uniform vec4 ds;
uniform float wdiv;
void main(void) {
    vec3 blur =
        (texture(uTexture, uv + vec2(ds.x * texsize.z, 0.0)).xyz + texture(uTexture, uv + vec2(-ds.x * texsize.z, 0.0)).xyz) * ws.x +
        (texture(uTexture, uv + vec2(ds.y * texsize.z, 0.0)).xyz + texture(uTexture, uv + vec2(-ds.y * texsize.z, 0.0)).xyz) * ws.y +
        (texture(uTexture, uv + vec2(ds.z * texsize.z, 0.0)).xyz + texture(uTexture, uv + vec2(-ds.z * texsize.z, 0.0)).xyz) * ws.z +
        (texture(uTexture, uv + vec2(ds.w * texsize.z, 0.0)).xyz + texture(uTexture, uv + vec2(-ds.w * texsize.z, 0.0)).xyz) * ws.w;
    blur.xyz *= wdiv;
    blur.xyz = blur.xyz * scale + bias;
    fragColor = vec4(blur, 1.0);
})";
/// `edge`: the light in the corners, what comes to it, and how fast.
inline constexpr char downFS[] = R"(
in vec2 uv;
uniform sampler2D uTexture;
uniform vec4 texsize;
uniform vec4 edge;
uniform vec4 ws;
uniform vec4 ds;
uniform float wdiv;
void main(void) {
    vec3 blur =
        (texture(uTexture, uv + vec2(0.0, ds.x * texsize.w)).xyz + texture(uTexture, uv + vec2(0.0, -ds.x * texsize.w)).xyz) * ws.x +
        (texture(uTexture, uv + vec2(0.0, ds.y * texsize.w)).xyz + texture(uTexture, uv + vec2(0.0, -ds.y * texsize.w)).xyz) * ws.y;
    blur.xyz *= wdiv;
    float t = min(min(uv.x, uv.y), 1.0 - max(uv.x, uv.y));
    t = sqrt(t);
    t = edge.x + edge.y * clamp(t * edge.z, 0.0, 1.0);
    blur.xyz *= t;
    fragColor = vec4(blur, 1.0);
})";
inline constexpr char layerVS[] = R"(#version 300 es
layout(location=0) in vec2 aPos;
layout(location=1) in vec2 aUv;
layout(location=2) in vec4 aColor;
uniform float uSize;
out vec4 vColor;
out vec2 vUv;
void main(void) {
    gl_Position = vec4(aPos, 0.0, 1.0);
    gl_PointSize = uSize;
    vColor = aColor;
    vUv = aUv;
})";
/// The points of the preset's own wave: butterchurn sets no size for them, and some drivers do not draw such points.
inline constexpr char dotVS[] = R"(#version 300 es
layout(location=0) in vec2 aPos;
void main(void) { gl_Position = vec4(aPos, 0.0, 1.0); })";
inline constexpr char flatFS[] = R"(
uniform vec4 u_color;
void main(void) { fragColor = u_color; })";
inline constexpr char colorFS[] = R"(
in vec4 vColor;
void main(void) { fragColor = vColor; })";
inline constexpr char imageFS[] = R"(
in vec4 vColor;
in vec2 vUv;
uniform sampler2D uTexture;
void main(void) { fragColor = texture(uTexture, vUv) * vColor; })";

/// A shader of a preset.
struct Shader : Source {
    GLuint id = 0;
    programs::Key key;
    /// A place in the shader and the place of its numbers. Only of those that it uses.
    std::vector<std::pair<GLint, int>> vectors, singles, wholes;
    /// The textures that it reads, in the order of their units. After those of every shader come the images.
    std::vector<int> units;
    Shader() = default;
    Shader(const Shader&) = delete;
    Shader& operator=(const Shader&) = delete;
    ~Shader() { if (id) glDeleteProgram(id); }

    /// `finish` must follow before the shader is used.
    void start(int stage) {
        if (id) glDeleteProgram(id);
        id = programs::start("#version 300 es\n", stage == MD_WARP ? warpVS : compositeVS, glsl.c_str(), key);
        glsl = {};
    }
    bool finish(std::string& message) {
        if (!programs::finish(id, key, message)) {
            id = 0;
            return false;
        }
        const auto at = [this](const std::string& name) { return glGetUniformLocation(id, name.c_str()); };
        for (auto* list : {&vectors, &singles, &wholes}) list->clear();
        units.clear();
        for (int i = 0; i < MD_CHURN_VECTORS; ++i) if (const GLint place = at(vectorNames[i]); place >= 0) vectors.push_back({place, 4 * i});
        for (int i = 0; i < numbers; ++i)
            if (const GLint place = at(numberNames[i]); place >= 0) (i < numbers - wholeNumbers ? singles : wholes).push_back({place, 4 * MD_CHURN_VECTORS + i});
        glUseProgram(id);
        for (const auto& t : textures)
            if (const GLint place = t.hasSize() ? at(std::string("texsize_") + t.name) : -1; place >= 0) {
                const float size = float(side(t.index));
                glUniform4f(place, size, size, 1 / size, 1 / size);
            }
        const int own = int(std::size(textures));
        for (int i = 0; i < own + int(images.size()); ++i) {
            const GLint place = at(std::string("sampler_") + (i < own ? textures[i].name : images[i - own].c_str()));
            if (place < 0) continue;
            glUniform1i(place, int(units.size()));
            units.push_back(i);
        }
        return true;
    }
};

/// Both shaders of a preset and its images. An image that the preset names but nobody has is not in the list.
struct Shaders {
    Shader stages[2];
    std::map<std::string, Dimensions> sizes;
    std::map<std::string, GLuint> sources;
    std::map<std::string, std::unique_ptr<Picture>> images;
    int blurs() const { return std::max(stages[0].blurs, stages[1].blurs); }
};

class Painter {
    GLuint pictures[milk::butterchurn::images]{};
    bool reference;
    int most = 0;
    GLuint across, down, flat, dot, color, image;
    /// Of `sampler_main` for a preset that repeats the picture or not, and of its other names.
    GLuint smooth[2]{}, sharp[2]{};
    enum { mesh, composite, quad, layers, arrays };
    GLuint vaos[arrays]{}, places[2]{}, streams[2]{}, orders[2]{}, corners = 0, vertices = 0;
    int columns = 0, rows = 0, used = 0;
    static constexpr int compositeColumns = 32, compositeRows = 24;

    static GLint at(GLuint program, const char* name) { return glGetUniformLocation(program, name); }
    static void bind(GLuint texture, GLuint sampler, int unit = 0, GLenum target = GL_TEXTURE_2D) {
        glActiveTexture(GL_TEXTURE0 + unit);
        glBindTexture(target, texture);
        glBindSampler(unit, sampler);
    }
    static void attribute(GLuint buffer, int index, int count, int stride = 0, int offset = 0) {
        glBindBuffer(GL_ARRAY_BUFFER, buffer);
        glEnableVertexAttribArray(index);
        glVertexAttribPointer(index, count, GL_FLOAT, GL_FALSE, stride, reinterpret_cast<const void*>(intptr_t(offset)));
    }
    GLuint picture(int index) {
        auto& id = pictures[index];
        if (id) return id;
        const int size = side(index), depth = index == 4 || index == 5 ? size : 1;
        std::vector<uint32_t> pixels(size_t(size) * size * depth);
        md_layer_noise(MD_LAYER_NOISES + index, reference, pixels.data());
        glGenTextures(1, &id);
        glActiveTexture(GL_TEXTURE0);
        const GLenum target = depth > 1 ? GL_TEXTURE_3D : GL_TEXTURE_2D;
        glBindTexture(target, id);
        // Not with glTexStorage3D(): Chrome on Direct3D then makes other smaller levels.
        if (depth > 1) glTexImage3D(target, 0, GL_RGBA, size, size, size, 0, GL_RGBA, GL_UNSIGNED_BYTE, pixels.data());
        else glTexImage2D(target, 0, GL_RGBA, size, size, 0, GL_RGBA, GL_UNSIGNED_BYTE, pixels.data());
        glGenerateMipmap(target);
        filter(target, id, GL_REPEAT, most);
        return id;
    }
    /// Makes the textures that the shaders need, before a pass has its own state.
    void prepare(Shaders& own) {
        glBindSampler(0, 0);
        for (const auto& shader : own.stages) for (const int unit : shader.units) {
            const int common = int(std::size(textures));
            if (unit < common) {
                if (textures[unit].kind == Texture::noise || textures[unit].kind == Texture::volume) picture(textures[unit].index);
                continue;
            }
            const auto& name = shader.images[unit - common];
            const auto source = own.sources.find(name);
            if (source == own.sources.end()) {
                picture(missing);
                continue;
            }
            auto& result = own.images[name];
            if (result) continue;
            // butterchurn makes the smaller levels in the way of the driver.
            const auto size = own.sizes.at(name);
            result = std::make_unique<Picture>();
            result->initialize(size.w, size.h);
            GLuint from = 0;
            glGenFramebuffers(1, &from);
            glBindFramebuffer(GL_READ_FRAMEBUFFER, from);
            glFramebufferTexture2D(GL_READ_FRAMEBUFFER, GL_COLOR_ATTACHMENT0, GL_TEXTURE_2D, source->second, 0);
            glBindFramebuffer(GL_DRAW_FRAMEBUFFER, result->fbo);
            glBlitFramebuffer(0, 0, size.w, size.h, 0, 0, size.w, size.h, GL_COLOR_BUFFER_BIT, GL_NEAREST);
            glDeleteFramebuffers(1, &from);
            result->makeLevels();
            result->filter(GL_REPEAT, most);
        }
    }
    /// Gives a shader its numbers and its textures. `main`: the picture that it reads.
    void use(Shaders& own, int stage, const float* values, bool wraps, const Canvas& canvas, const Picture& main) {
        const auto& shader = own.stages[stage];
        glUseProgram(shader.id);
        for (const auto& [place, from] : shader.vectors) glUniform4fv(place, 1, values + from);
        for (const auto& [place, from] : shader.singles) glUniform1f(place, values[from]);
        for (const auto& [place, from] : shader.wholes) glUniform1i(place, int(values[from]));
        const int common = int(std::size(textures));
        for (int unit = 0; unit < int(shader.units.size()); ++unit) {
            const int which = shader.units[unit];
            if (which >= common) {
                const auto known = own.images.find(shader.images[which - common]);
                bind(known == own.images.end() ? pictures[missing] : known->second->texture, 0, unit);
                continue;
            }
            const auto& t = textures[which];
            const bool repeats = which ? t.repeats : wraps;
            switch (t.kind) {
                case Texture::picture: bind(main.texture, (t.smooth ? smooth : sharp)[repeats], unit); break;
                case Texture::blur: bind(canvas.blurs[2 * t.index + 1].texture, 0, unit); break;
                case Texture::noise: bind(pictures[t.index], t.smooth ? 0 : sharp[1], unit); break;
                case Texture::volume: bind(pictures[t.index], 0, unit, GL_TEXTURE_3D); break;
            }
        }
        used = int(shader.units.size());
    }
    void unbind() {
        for (; used > 0; --used) {
            bind(0, 0, used - 1);
            glBindTexture(GL_TEXTURE_3D, 0);
        }
        glActiveTexture(GL_TEXTURE0);
    }
    void setMesh(int which, int w, int h) {
        glBindVertexArray(vaos[which]);
        const auto list = meshPlaces(w, h);
        glBindBuffer(GL_ARRAY_BUFFER, places[which]);
        glBufferData(GL_ARRAY_BUFFER, list.size() * 4, list.data(), GL_STATIC_DRAW);
        const auto order = meshOrder(w, h);
        glBindBuffer(GL_ELEMENT_ARRAY_BUFFER, orders[which]);
        glBufferData(GL_ELEMENT_ARRAY_BUFFER, order.size() * 2, order.data(), GL_STATIC_DRAW);
    }
    /// `over`: the picture stays below it.
    void drawMesh(int which, const float* data, int parts, int w, int h, bool over) {
        if (over) {
            glEnable(GL_BLEND);
            glBlendFunc(GL_SRC_ALPHA, GL_ONE_MINUS_SRC_ALPHA);
        } else glDisable(GL_BLEND);
        glBindVertexArray(vaos[which]);
        glBindBuffer(GL_ARRAY_BUFFER, streams[which]);
        glBufferData(GL_ARRAY_BUFFER, (w + 1) * (h + 1) * parts * 4, data, GL_STREAM_DRAW);
        glDrawElements(GL_TRIANGLES, w * h * 6, GL_UNSIGNED_SHORT, nullptr);
        unbind();
    }
    void drawBlurs(const Canvas& canvas, const MDLayers& frame, const Picture& picture, int blurs) {
        glDisable(GL_BLEND);
        glBindVertexArray(vaos[quad]);
        for (int pass = 0; pass < blurs * 2; ++pass) {
            const int kind = pass % 2;
            const auto& [from, size] = canvas.passes[pass];
            const auto& n = blurNumbers()[kind];
            const GLuint program = kind ? down : across;
            canvas.blurs[pass].drawTo();
            glUseProgram(program);
            bind(pass ? canvas.blurs[pass - 1].texture : picture.texture, smooth[frame.wrap != 0]);
            glUniform4f(at(program, "texsize"), float(from.w), float(from.h), float(1. / from.w), float(1. / from.h));
            glUniform4fv(at(program, "ws"), 1, n.weights);
            glUniform4fv(at(program, "ds"), 1, n.places);
            glUniform1f(at(program, "wdiv"), n.scale);
            if (kind) glUniform4f(at(program, "edge"), pass == 1 ? frame.blurRest : 1, pass == 1 ? frame.blurEdge : 0, 5, 0);
            else {
                glUniform1f(at(program, "scale"), frame.blurScale[pass / 2]);
                glUniform1f(at(program, "bias"), frame.blurBias[pass / 2]);
            }
            glDrawArrays(GL_TRIANGLE_STRIP, 0, 4);
            glBindSampler(0, 0);
            canvas.blurs[pass].makeLevels();
        }
    }
    void drawLayers(const MDLayers& frame, const Picture& last) {
        static constexpr GLenum modes[]{GL_POINTS, GL_LINES, GL_LINE_STRIP, GL_TRIANGLES, GL_TRIANGLES, GL_TRIANGLE_FAN, GL_LINE_LOOP, GL_TRIANGLE_STRIP};
        if (!frame.drawCount) return;
        glBindVertexArray(vaos[layers]);
        glBindBuffer(GL_ARRAY_BUFFER, vertices);
        glBufferData(GL_ARRAY_BUFFER, frame.vertexCount * 32, frame.vertices, GL_STREAM_DRAW);
        glLineWidth(1);
        glEnable(GL_BLEND);
        for (int i = 0; i < frame.drawCount; ++i) {
            const auto& d = frame.draws[i];
            const GLuint program = d.texture < 0 ? d.pointSize ? flat : dot : d.texture ? image : color;
            glUseProgram(program);
            glUniform1f(at(program, "uSize"), d.pointSize);
            if (d.texture < 0) glUniform4fv(at(program, "u_color"), 1, frame.vertices + 8 * d.first + 4);
            if (d.texture > 0) bind(last.texture, smooth[(d.texture > 1 ? frame.oldWrap : frame.ownWrap) != 0]);
            glBlendFunc(GL_SRC_ALPHA, d.blend == MD_LAYER_ADD ? GL_ONE : GL_ONE_MINUS_SRC_ALPHA);
            glDrawArrays(modes[d.primitive], d.first, d.count);
        }
    }

public:
    /// `same`: the noise is that of a comparison with butterchurn.
    explicit Painter(bool same) : reference(same) {
        const std::string all = std::string(" ") + reinterpret_cast<const char*>(glGetString(GL_EXTENSIONS)) + " ";
        if (all.find(" GL_EXT_texture_filter_anisotropic ") != std::string::npos) glGetIntegerv(mostAnisotropy, &most);
        const std::string start = head;
        across = projectm::link(blurVS, start + acrossFS);
        down = projectm::link(blurVS, start + downFS);
        flat = projectm::link(layerVS, start + flatFS);
        dot = projectm::link(dotVS, start + flatFS);
        color = projectm::link(layerVS, start + colorFS);
        image = projectm::link(layerVS, start + imageFS);
        const auto sampler = [](GLint less, GLint more, GLint wrap) {
            GLuint id = 0;
            glGenSamplers(1, &id);
            glSamplerParameteri(id, GL_TEXTURE_MIN_FILTER, less);
            glSamplerParameteri(id, GL_TEXTURE_MAG_FILTER, more);
            glSamplerParameteri(id, GL_TEXTURE_WRAP_S, wrap);
            glSamplerParameteri(id, GL_TEXTURE_WRAP_T, wrap);
            return id;
        };
        for (int i = 0; i < 2; ++i) {
            const GLint wrap = i ? GL_REPEAT : GL_CLAMP_TO_EDGE;
            smooth[i] = sampler(GL_LINEAR_MIPMAP_LINEAR, GL_LINEAR, wrap);
            sharp[i] = sampler(GL_NEAREST_MIPMAP_NEAREST, GL_NEAREST, wrap);
        }
        glGenVertexArrays(arrays, vaos);
        glGenBuffers(2, places);
        glGenBuffers(2, streams);
        glGenBuffers(2, orders);
        glGenBuffers(1, &corners);
        glGenBuffers(1, &vertices);
        for (int i = 0; i < 2; ++i) {
            glBindVertexArray(vaos[i]);
            attribute(places[i], 0, 2);
            attribute(streams[i], 1, i == mesh ? 3 : 4);
        }
        setMesh(composite, compositeColumns, compositeRows);
        glBindVertexArray(vaos[quad]);
        attribute(corners, 0, 2);
        constexpr float ends[]{-1, -1, 1, -1, -1, 1, 1, 1};
        glBufferData(GL_ARRAY_BUFFER, sizeof(ends), ends, GL_STATIC_DRAW);
        glBindVertexArray(vaos[layers]);
        attribute(vertices, 0, 2, 32);
        attribute(vertices, 1, 2, 32, 8);
        attribute(vertices, 2, 4, 32, 16);
        glBindVertexArray(0);
    }
    Painter(const Painter&) = delete;
    Painter& operator=(const Painter&) = delete;
    ~Painter() {
        for (const GLuint program : {across, down, flat, dot, color, image}) glDeleteProgram(program);
        glDeleteSamplers(2, smooth);
        glDeleteSamplers(2, sharp);
        glDeleteVertexArrays(arrays, vaos);
        for (auto* list : {places, streams, orders}) glDeleteBuffers(2, list);
        glDeleteBuffers(1, &corners);
        glDeleteBuffers(1, &vertices);
        glDeleteTextures(milk::butterchurn::images, pictures);
    }

    /// Draws a frame and returns its picture, whose first row is the bottom one. `old`: the shaders of the preset that fades out, or NULL.
    GLuint draw(Canvas& canvas, Shaders& own, Shaders* old, const MDLayers& frame, int w, int h) {
        glDisable(GL_CULL_FACE);
        glDisable(GL_DEPTH_TEST);
        glDisable(GL_SCISSOR_TEST);
        glDisable(GL_DITHER);
        glColorMask(GL_TRUE, GL_TRUE, GL_TRUE, GL_TRUE);
        glBlendEquation(GL_FUNC_ADD);
        canvas.resize(w, h, most);
        prepare(own);
        if (!frame.oldGrid) old = nullptr;
        if (old) prepare(*old);
        const auto &last = canvas.pictures[canvas.last], &next = canvas.pictures[1 - canvas.last];
        last.makeLevels();
        next.drawTo();
        if (columns != frame.columns || rows != frame.rows) setMesh(mesh, columns = frame.columns, rows = frame.rows);
        const auto warp = [&](Shaders& shaders, const float* values, bool wraps, bool over) {
            if (!shaders.stages[MD_WARP].id) return;
            use(shaders, MD_WARP, values, wraps, canvas, last);
            drawMesh(mesh, frame.mesh, 3, columns, rows, over);
        };
        if (old) warp(*old, frame.oldWarpValues, frame.oldWrap != 0, false);
        warp(own, frame.warpValues, frame.wrap != 0, old);
        drawBlurs(canvas, frame, next, own.blurs());
        next.drawTo();
        drawLayers(frame, last);
        canvas.screen.drawTo();
        const auto show = [&](Shaders& shaders, const float* values, const float* grid, bool wraps, bool over) {
            if (!shaders.stages[MD_COMP].id) return;
            use(shaders, MD_COMP, values, wraps, canvas, next);
            drawMesh(composite, grid, 4, compositeColumns, compositeRows, over);
        };
        if (old) show(*old, frame.oldCompValues, frame.oldGrid, frame.oldWrap != 0, false);
        show(own, frame.compValues, frame.grid, frame.wrap != 0, old);
        canvas.last = 1 - canvas.last;
        glBindVertexArray(0);
        return canvas.screen.texture;
    }
};
}
