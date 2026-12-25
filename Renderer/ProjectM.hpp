#pragma once
#include "HLSLParser/Translate.hpp"
#include "Scene.hpp"
#include <cctype>
#include <cstring>
#include <functional>
#include <set>

/// What the renderers share for the mode `projectM`: the textures that a shader names, their order, and the meshes.
namespace milk::projectm {
struct Texture {
    /// none: projectM found no image and declares nothing. blank: it did not know the name.
    enum Kind { none, main, blur, noise, image, blank } kind = none;
    /// Of a noise, in the order of `md_layer_noise`.
    int index = 0;
    /// Of an image, what the renderer gave as its own mark.
    uintptr_t id = 0;
    int width = 1, height = 1;
};

/// The image with this name, or any one whose name starts so.
using Find = std::function<Texture(const std::string& name, bool any)>;

/// A texture as a shader sees it: `sampler_` and `texsize_` before its two names, and how to read it.
struct Unit {
    std::string sampler, size;
    Texture texture;
    bool repeats = true, smooth = true;

    static constexpr const char* noises[MD_LAYER_NOISES]{"noise_lq_lite", "noise_lq", "noise_mq", "noise_hq", "noisevol_lq", "noisevol_hq"};
    bool isVolume() const { return texture.kind == Texture::noise && texture.index >= 4; }

    /// The name without the mark of how to read it.
    static std::string plain(const std::string& name) { return name.size() > 3 && name[2] == '_' ? name.substr(3) : name; }
    explicit Unit(const std::string& name = "") : sampler(name), size(plain(name)) {
        const auto mark = size.size() < name.size() ? lower(name.substr(0, 2)) : "";
        repeats = mark != "fc" && mark != "cf" && mark != "pc" && mark != "cp";
        smooth = mark != "pc" && mark != "cp" && mark != "pw" && mark != "wp";
    }
    /// `rand00` of `rand00_name`, else an empty text.
    static std::string brief(const std::string& name) {
        return name.size() > 7 && !name.compare(0, 4, "rand") && name[6] == '_' ? name.substr(0, 6) : "";
    }
    std::string samplerText() const {
        if (texture.kind == Texture::none) return "";
        std::string text = std::string("uniform ") + (isVolume() ? "sampler3D" : "sampler2D") + " sampler_" + sampler + ";\n";
        if (const auto name = brief(sampler); !name.empty()) text += "uniform sampler2D sampler_" + name + ";\n";
        return text;
    }
    std::string sizeText() const {
        if (texture.kind == Texture::none || texture.kind == Texture::blur) return "";
        std::string text = "uniform float4 texsize_" + size + ";\n";
        if (const auto name = brief(size); !name.empty()) text += "uniform float4 texsize_" + name + ";\n";
        return text;
    }
};

/// The images of `rand00`…`rand15` with the names of their first use, which projectM then declares for each use.
using Randoms = std::map<int, Unit>;

/// The texture for a name of a shader.
inline Unit findUnit(const std::string& name, const Find& find, Randoms& randoms) {
    Unit result(name);
    const auto base = lower(result.size);
    if (base == "main") {
        result.size = "main";
        result.texture.kind = Texture::main;
        return result;
    }
    if (base.size() >= 6 && !base.compare(0, 4, "rand") && std::isdigit((unsigned char)base[4]) && std::isdigit((unsigned char)base[5])) {
        const int slot = (base[4] - '0') * 10 + base[5] - '0';
        if (slot <= 15) {
            if (const auto known = randoms.find(slot); known != randoms.end()) return known->second;
            const auto whole = lower(name);
            result = Unit();
            result.texture = find(whole.size() > 7 && whole[6] == '_' ? whole.substr(7) : "", true);
            if (result.texture.kind != Texture::none) result.sampler = result.size = name;
            return randoms[slot] = result;
        }
    }
    for (int i = 0; i < MD_LAYER_NOISES; ++i)
        if (result.size == Unit::noises[i]) {
            const int side = i == 0 || i >= 4 ? 32 : 256;
            result.texture = {Texture::noise, i, 0, side, side};
            return result;
        }
    result.texture = find(base, false);
    if (result.texture.kind == Texture::none) result.texture.kind = Texture::blank;
    return result;
}

/// Whether a compiler of GLSL refuses what the translator made, so that projectM shows its plain shader. Direct3D has no such compiler,
/// and some drivers of OpenGL accept more than others. These are the cases of the 10,347 presets of the tests.
inline const char* refusal(const std::string& glsl) {
    const auto isName = [&](size_t at) { return at < glsl.size() && (std::isalnum((unsigned char)glsl[at]) || glsl[at] == '_'); };
    const std::string array = "= vec4[](";
    for (size_t at = 0; (at = glsl.find(array, at)) != std::string::npos;) {
        at += array.size();
        while (at < glsl.size() && glsl[at] == ' ') ++at;
        if (glsl.compare(at, 4, "vec4")) return "An array of vectors from single numbers";
    }
    for (size_t at = 0; (at = glsl.find("sample", at)) != std::string::npos; at += 6)
        if (!isName(at + 6) && (!at || !isName(at - 1))) return "`sample` is a reserved word";
    // The translator starts and ends each function at the start of a line.
    for (const char* type : {"\nfloat ", "\nvec2 ", "\nvec3 ", "\nvec4 ", "\nint ", "\nbool "})
        for (size_t at = 0; (at = glsl.find(type, at)) != std::string::npos; ++at) {
            const size_t open = glsl.find_first_of("(;=\n", at + 1), end = glsl.find("\n}", at);
            if (open == std::string::npos || glsl[open] != '(' || end == std::string::npos) continue;
            if (glsl.find("return", open) > end) return "A function without a result";
        }
    return nullptr;
}

/// A shader of a preset as text.
struct Source {
    /// First those of the picture, then the others without the blurs.
    std::vector<Unit> units;
    int blurs = 0;
    /// What the translator read, and what it made.
    std::string hlsl, glsl;

    /// false: the translator refuses the shader.
    bool describe(const MDLayerShader& source, const Find& find, Randoms& randoms, std::string& message) {
        units.clear();
        blurs = 0;
        std::set<std::string> samplers, sizes;
        std::vector<Unit> others;
        for (const char* at = source.samplers; *at;) {
            const char* end = std::strchr(at, '\n');
            const std::string name(at, end);
            at = end + 1;
            const auto base = lower(Unit::plain(name));
            if (base == "blur1" || base == "blur2" || base == "blur3") {
                blurs = std::max(blurs, base[4] - '0');
                continue;
            }
            const auto next = findUnit(name, find, randoms);
            samplers.insert(next.samplerText());
            sizes.insert(next.sizeText());
            (next.texture.kind == Texture::main ? units : others).push_back(next);
        }
        units.insert(units.end(), others.begin(), others.end());
        for (int i = 1; i <= blurs; ++i) samplers.insert("uniform sampler2D sampler_blur" + std::to_string(i) + ";\n");
        // Each goes before all others.
        std::string declarations;
        for (const auto& list : {sizes, samplers}) for (const auto& line : list) declarations.insert(0, line);
        glsl = hlsl::translate(source.text, declarations, hlsl, message);
        const char* reason = refusal(glsl);
        if (reason) message = reason;
        return !glsl.empty() && !reason;
    }

    /// Calls `op(place, unit, blur)` for each texture in the order of projectM. A blur has no unit. All `count` blurs of the preset have a
    /// place between those of the picture and the others. Returns the number of places.
    template<class Op> int eachUnit(int count, Op&& op) const {
        int place = 0;
        size_t next = 0;
        while (next < units.size() && units[next].texture.kind == Texture::main) op(place++, &units[next++], 0);
        for (int i = 0; i < count; ++i) op(place++, static_cast<const Unit*>(nullptr), i);
        while (next < units.size()) op(place++, &units[next++], 0);
        return place;
    }
};

/// The six ways in which projectM goes from one preset to the next, in GLSL and in HLSL with its names for the types. `older` and `newer`
/// read the pictures. `place`: the pixel, counted from the bottom left. `n`: from PMEffect.swift.
inline constexpr char effectSource[] = R"(
vec3 both(vec2 at, float share) { return mix(older(at), newer(at), share); }
float grain(vec2 cell, float rate) { return fract(abs(sin(cell.x * 180. + cell.y * 3077.) * rate)); }
// Smooth noise from -1 to 1.
float cloud(vec2 at, float rate) {
    vec2 cell = floor(at), part = fract(at);
    part = part * part * (3. - 2. * part);
    float lower = mix(grain(cell, rate), grain(cell + vec2(1., 0.), rate), part.x);
    float upper = mix(grain(cell + vec2(0., 1.), rate), grain(cell + vec2(1., 1.), rate), part.x);
    return mix(lower, upper, part.y) * 2. - 1.;
}
vec3 change(vec2 place, vec2 size, int effect, float progress, vec3 n) {
    vec2 at = place / size, middle = at - .5;
    float slope = size.y / size.x;
    if (effect == 1) {
        // A circle with a soft edge. The new picture grows from the middle, or the old one shrinks to it.
        float outside = clamp((length(vec2(middle.x / slope, middle.y)) - length(vec2(.5 / slope, .5)) * n.z) / n.y, 0., 1.);
        return both(at, n.x > 0. ? 1. - outside : outside);
    }
    if (effect == 2) {
        // Clouds that cover more and more.
        float sum = 0., weight = 1.;
        for (int i = 1; i <= 16; ++i) {
            sum += cloud(vec2(at.x, at.y * slope) * (float(i) * n.y), n.x) * weight;
            weight *= .5;
        }
        float share = clamp((progress + .1 - (sum * .25 + .5)) * 5., 0., 1.);
        return both(at, share * share * (3. - 2. * share));
    }
    if (effect == 4) {
        // A soft line that crosses the picture at any angle.
        float along = (dot(middle, n.xy) + .5) / (1. + 2. * n.z) + n.z;
        return both(at, 1. - smoothstep(progress, progress + n.z, along));
    }
    if (effect == 5) {
        // The new picture unfolds from one side, and the old one folds.
        float side = n.x < 1. ? at.x : n.x < 2. ? 1. - at.x : n.x < 3. ? at.y : 1. - at.y;
        float share = smoothstep(0., 1., progress * 2. + side - 1.);
        return mix(older(middle * (1. - share) + .5), newer(middle * share + .5), share);
    }
    if (effect == 6) {
        // Both pictures blur to the middle.
        float shift = fract(sin(dot(vec3(place, .5), vec3(12.9898, 78.233, 151.7182))) * 43758.5453) * .5, total = 0.;
        vec3 sum = vec3(0., 0., 0.);
        for (int i = 0; i <= 20; ++i) {
            float part = (float(i) + shift) / 20., weight = part - part * part;
            sum += both(at - middle * part * n.y, n.x) * weight;
            total += weight;
        }
        return sum / total;
    }
    return both(at, progress);
}
)";

/// How many blurs a frame needs.
template<class Stage> int blurs(const Stage (&stages)[2], const MDLayers& frame) {
    return std::max(frame.warpValues ? stages[MD_WARP].blurs : 0, frame.compValues ? stages[MD_COMP].blurs : 0);
}

/// The sizes of the pictures of the blur, two for each level.
inline std::array<Dimensions, 6> blurSizes(int w, int h) {
    std::array<Dimensions, 6> sizes;
    for (int i = 0; i < 6; ++i) {
        if (i < 2 || i % 2 == 0) {
            w = std::max(16, w / 2);
            h = std::max(16, h / 2);
        }
        sizes[i] = {(w + 3) / 16 * 16, (h + 3) / 4 * 4};
    }
    return sizes;
}

/// The triangles of the warp go from the edges to the middle lines of the picture.
inline std::vector<uint32_t> meshOrder(int w, int h) {
    std::vector<uint32_t> list;
    list.reserve(size_t(w) * h * 6);
    for (int quarter = 0; quarter < 4; ++quarter)
        for (int row = 0; row < h / 2; ++row)
            for (int column = 0; column < w / 2; ++column) {
                const int x = quarter & 1 ? w - 1 - column : column, y = quarter & 2 ? h - 1 - row : row;
                const uint32_t a = x + y * (w + 1), b = a + w + 1;
                list.insert(list.end(), {a, a + 1, b, a + 1, b, b + 1});
            }
    return list;
}
}
