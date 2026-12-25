#pragma once
#include "HLSLParser/Translate.hpp"
#include "Scene.hpp"
#include <algorithm>
#include <array>
#include <cctype>
#include <cmath>
#include <set>
#include <string>
#include <string_view>
#include <vector>

/// What the renderers share for the mode `butterchurn`: the text of the shaders and the sizes. The shaders are those of butterchurn 2.6.7
/// (Jordan Berg, MIT license), which are in GLSL ES 3.00.
namespace milk::butterchurn {
/// The numbers of a shader in the order of `MD_CHURN_VALUES`: first vectors, then single ones, of which the last four are whole.
inline constexpr const char* vectorNames[MD_CHURN_VECTORS]{"rand_frame", "rand_preset", "_qa", "_qb", "_qc", "_qd", "_qe", "_qf", "_qg", "_qh",
    "slow_roam_cos", "roam_cos", "slow_roam_sin", "roam_sin", "aspect", "texsize"};
inline constexpr const char* numberNames[]{"bass", "mid", "treb", "vol", "bass_att", "mid_att", "treb_att", "vol_att", "time", "frame", "fps", "decay",
    "blur1_min", "blur1_max", "blur2_min", "blur2_max", "blur3_min", "blur3_max", "scale1", "scale2", "scale3", "bias1", "bias2", "bias3",
    "gammaAdj", "echo_zoom", "echo_alpha", "echo_orientation", "fShader", "invert", "brighten", "darken", "solarize"};
inline constexpr int numbers = int(std::size(numberNames)), wholeNumbers = 4;
static_assert(4 * MD_CHURN_VECTORS + numbers == MD_CHURN_VALUES);

/// A texture that every shader has.
struct Texture {
    enum Kind { picture, blur, noise, volume };
    const char* name;
    Kind kind;
    /// Of a blur its level, of a noise its place after those of projectM.
    int index;
    bool repeats = true, smooth = true;
    /// Whether a shader has its width and height as `texsize_`. They are not constants there: compilers round such formulas in another way.
    constexpr bool hasSize() const { return (kind == noise || kind == volume) && smooth; }
};
/// `sampler_main` repeats when the preset wants it.
inline constexpr Texture textures[]{{"main", Texture::picture, 0}, {"fw_main", Texture::picture, 1}, {"fc_main", Texture::picture, 2, false},
    {"pw_main", Texture::picture, 3, true, false}, {"pc_main", Texture::picture, 4, false, false}, {"blur1", Texture::blur, 0}, {"blur2", Texture::blur, 1},
    {"blur3", Texture::blur, 2}, {"noise_lq", Texture::noise, 0}, {"noise_lq_lite", Texture::noise, 1}, {"noise_mq", Texture::noise, 2},
    {"noise_hq", Texture::noise, 3}, {"pw_noise_lq", Texture::noise, 0, true, false}, {"noisevol_lq", Texture::volume, 4}, {"noisevol_hq", Texture::volume, 5}};
/// The place of the image for a missing one, and all of them.
inline constexpr int missing = 6, images = 7;
/// Width and height of a noise or of that image.
inline constexpr int side(int index) { return index == missing ? 128 : index == 1 || index >= 4 ? 32 : 256; }

/// A shader of a preset, or the fixed one for an empty text.
struct Source {
    /// The highest blur that it reads.
    int blurs = 0;
    /// The images that it names.
    std::vector<std::string> images;
    std::string glsl;

    /// false: the converter of butterchurn refuses the shader.
    bool describe(int stage, const char* text, std::string& message) {
        images.clear();
        blurs = 0;
        // Variables that butterchurn sets in its main(), where the code of a published preset is.
        const std::vector<Variable> variables = stage == MD_WARP
            ? std::vector<Variable>{{"float", "rad", "length(uv_orig - 0.5)"}, {"float", "ang", "atan(uv_orig.x - 0.5, uv_orig.y - 0.5)"}, {"vec3", "hue_shader", "vec3(1.0)"}}
            : std::vector<Variable>{{"vec2", "uv_orig", "uv"}, {"float", "rad", "length(uv - 0.5)"}, {"float", "ang", "atan(uv.x - 0.5, uv.y - 0.5)"}, {"vec3", "hue_shader", "vColor.rgb"}};
        std::string shared, set;
        std::string own, call = stage == MD_WARP ? "ret = texture(sampler_main, uv).rgb * decay;" : fixedComposite;
        const std::string_view given = text;
        if (const auto body = given.find("shader_body"); body != given.npos) {
            // The GLSL of a preset that butterchurn publishes. Its code is in main() and what is before it outside.
            const auto from = std::min(given.find('{', body), given.size() - 1) + 1, to = std::max(given.rfind('}'), from);
            own = functions(std::string(given.substr(0, body)));
            call = std::string(given.substr(from, to == given.npos ? to : to - from));
            // The names of older GLSL, which butterchurn replaces.
            for (const std::string_view old : {"texture2D", "texture3D"})
                for (size_t at = 0; (at = call.find(old, at)) != std::string::npos;) call.replace(at, old.size(), "texture");
            for (const auto& v : variables)
                if (uses(call, v.name) && !uses(call, v.name, std::string(v.type) + ' ')) set += std::string("    ") + v.type + ' ' + v.name + " = " + v.value + ";\n";
            if (uses(own + call, "PI")) shared += "const float PI = 3.141592653589793;\n";
        } else if (*text) {
            const auto whole = hlsl::convert(text, "main_shader_sentinel", message);
            if (whole.empty()) return false;
            own = functions(whole);
            const auto start = own.find(entry);
            if (start == std::string::npos) return false;
            const auto before = own.substr(0, start), body = own.substr(start);
            std::string local;
            for (const auto& v : variables) {
                const bool isDeclared = uses(body, v.name, "float ") || uses(body, v.name, "vec2 ") || uses(body, v.name, "vec3 ");
                const std::string value = std::string(v.name) + " = " + v.value + ';';
                if (uses(body, v.name) && !isDeclared) local += ' ' + std::string(v.type) + ' ' + value;
                // Another function of the preset can use it only as a global one. Such a shader does not work in butterchurn.
                if (!uses(before, v.name) && !isDeclared) continue;
                shared += std::string(v.type) + ' ' + v.name + ";\n";
                set += "    " + value + '\n';
            }
            own.insert(start + entry.size(), local);
            call = "vec4 result = main_shader_sentinel(uv); ret = result.rgb;";
        }
        for (int i = 1; i <= 3; ++i) if ((own + call).find("sampler_blur" + std::to_string(i)) != std::string::npos) blurs = i;
        std::string out = "#version 300 es\nprecision highp float;\nprecision highp int;\nprecision mediump sampler2D;\nprecision mediump sampler3D;\n";
        out += stage == MD_WARP ? "in vec2 uv;\nin vec2 uv_orig;\nin vec4 vColor;\n" : "in vec2 vUv;\nin vec4 vColor;\n";
        out += "out vec4 fragColor;\nconst float progress = 0.0;\n" + shared;
        for (const auto& t : textures) out += std::string("uniform ") + (t.kind == Texture::volume ? "sampler3D" : "sampler2D") + " sampler_" + t.name + ";\n";
        for (const auto& name : images) out += "uniform sampler2D sampler_" + name + ";\n";
        for (const char* name : vectorNames) out += std::string("uniform vec4 ") + name + ";\n";
        for (int i = 0; i < numbers; ++i) out += std::string("uniform ") + (i < numbers - wholeNumbers ? "float " : "int ") + numberNames[i] + ";\n";
        for (const auto& t : textures) if (t.hasSize()) out += std::string("uniform vec4 texsize_") + t.name + ";\n";
        for (int i = 0; i < 32; ++i) out += "#define q" + std::to_string(i + 1) + " _q" + char('a' + i / 4) + '.' + "xyzw"[i % 4] + '\n';
        out += own;
        out += "\nvoid main(void) {\n    vec3 ret;\n";
        if (stage == MD_COMP) out += "    vec2 uv = vUv;\n    uv.y = 1.0 - uv.y;\n" + std::string(*text ? "" : "    vec3 hue_shader = vColor.rgb;\n") + set;
        else out += set;
        glsl = out + "    " + call + (stage == MD_WARP ? "\n    fragColor = vec4(ret, 1.0) * vColor;\n}" : "\n    fragColor = vec4(ret, vColor.a);\n}");
        return true;
    }

private:
    struct Variable { const char *type, *name, *value; };
    static constexpr std::string_view entry = "vec4 main_shader_sentinel(vec2 uv) {";
    /// Whether the text has this name, after `before` if that is not empty.
    static bool uses(std::string_view text, std::string_view name, std::string_view before = {}) {
        const auto isPart = [](char c) { return std::isalnum(static_cast<unsigned char>(c)) || c == '_'; };
        for (size_t at = 0; (at = text.find(name, at)) != std::string_view::npos; at += name.size()) {
            const bool isWhole = !(at && isPart(text[at - 1])) && !(at + name.size() < text.size() && isPart(text[at + name.size()]));
            if (isWhole && (before.empty() || (at >= before.size() && text.substr(at - before.size(), before.size()) == before))) return true;
        }
        return false;
    }
    static constexpr char fixedComposite[] = R"(
    float orient_horiz = mod(echo_orientation, 2.0);
    float orient_x = (orient_horiz != 0.0) ? -1.0 : 1.0;
    float orient_y = (echo_orientation >= 2.0) ? -1.0 : 1.0;
    vec2 uv_echo = ((uv - 0.5) * (1.0 / echo_zoom) * vec2(orient_x, orient_y)) + 0.5;
    ret = mix(texture(sampler_main, uv).rgb, texture(sampler_main, uv_echo).rgb, echo_alpha);
    ret *= gammaAdj;
    if (fShader >= 1.0) {
        ret *= hue_shader;
    } else if (fShader > 0.001) {
        ret *= (1.0 - fShader) + (fShader * hue_shader);
    }
    if (brighten != 0) ret = sqrt(ret);
    if (darken != 0) ret = ret * ret;
    if (solarize != 0) ret = ret * (1.0 - ret) * 4.0;
    if (invert != 0) ret = 1.0 - ret;)";

    /// The names in the header of the converter (`BCShader`), for which butterchurn has its own declarations.
    static const std::set<std::string, std::less<>>& known() {
        static const auto names = [] {
            std::set<std::string, std::less<>> all{"rad", "ang", "uv_orig", "hue_shader", "progress"};
            for (const char* name : vectorNames) all.insert(name);
            for (const char* name : numberNames) all.insert(name);
            for (int i = 1; i <= 32; ++i) all.insert("q" + std::to_string(i));
            for (const auto& t : textures) {
                all.insert(std::string("sampler_") + t.name);
                if (t.hasSize()) all.insert(std::string("texsize_") + t.name);
            }
            return all;
        }();
        return names;
    }
    /// What a preset has itself: the translated shader without its header, its inputs and its main(). Also finds the images.
    std::string functions(std::string_view whole) {
        std::string out;
        whole = whole.substr(0, whole.find("\nvoid main() {"));
        while (!whole.empty()) {
            const auto end = std::min(whole.find('\n'), whole.size() - 1);
            const auto line = whole.substr(0, end + 1);
            whole.remove_prefix(end + 1);
            const auto starts = [&](std::string_view word) { return line.substr(0, word.size()) == word; };
            if (starts("#version") || starts("precision ") || starts("in ") || starts("out ")) continue;
            // `type name;` and `type name = value;`. A sampler without `uniform` is the same in HLSL.
            const auto space = line.find(' '), from = starts("uniform ") ? line.find(' ', space + 1) : space;
            if (from != std::string_view::npos && line[0] != ' ') {
                const auto name = line.substr(from + 1, line.find_first_of(" ;=(,[", from + 1) - from - 1);
                const auto after = from + 1 + name.size();
                const bool isVariable = line.substr(after, 1) == ";" || line.substr(after, 2) == " =";
                if (isVariable && known().count(name)) continue;
                const bool isImage = isVariable && (starts("uniform sampler2D sampler_") || starts("sampler2D sampler_"));
                if (isImage && std::find(images.begin(), images.end(), name.substr(8)) == images.end()) images.emplace_back(name.substr(8));
                if (isImage || starts("uniform ")) continue;
            }
            out += line;
        }
        return out;
    }
};

/// The size of a picture of the blur at this share of the whole one.
inline Dimensions blurSize(int w, int h, double share) {
    return {16 * int(std::floor((std::max(w * share, 16.) + 3) / 16)), 4 * int(std::floor((std::max(h * share, 16.) + 3) / 4))};
}
/// The passes of the blur: across and down for each level. `from` is the size that a pass takes for its source, which can differ from the real one.
struct BlurPass { Dimensions from, size; };
inline std::array<BlurPass, 6> blurPasses(int w, int h) {
    constexpr double across[]{0.5, 0.125, 0.0625}, down[]{0.25, 0.125, 0.0625};
    std::array<BlurPass, 6> passes;
    for (int i = 0; i < 3; ++i) {
        passes[2 * i] = {blurSize(w, h, i ? down[i - 1] : 1), blurSize(w, h, across[i])};
        passes[2 * i + 1] = {passes[2 * i].size, blurSize(w, h, down[i])};
    }
    return passes;
}
struct BlurNumbers { float weights[4], places[4], scale; };
/// Those of a pass across and of one down.
inline const BlurNumbers (&blurNumbers())[2] {
    static const auto make = [](bool down) {
        constexpr double w[]{4, 3.8, 3.5, 2.9, 1.9, 1.2, 0.7, 0.3};
        if (!down) {
            const double a = w[0] + w[1], b = w[2] + w[3], c = w[4] + w[5], d = w[6] + w[7];
            return BlurNumbers{{float(a), float(b), float(c), float(d)},
                               {float(0 + 2 * w[1] / a), float(2 + 2 * w[3] / b), float(4 + 2 * w[5] / c), float(6 + 2 * w[7] / d)}, float(0.5 / (a + b + c + d))};
        }
        const double a = w[0] + w[1] + w[2] + w[3], b = w[4] + w[5] + w[6] + w[7];
        return BlurNumbers{{float(a), float(b)}, {float(0 + (w[2] + w[3]) / a * 2), float(2 + (w[6] + w[7]) / b * 2)}, float(1 / (2 * (a + b)))};
    };
    static const BlurNumbers both[2]{make(false), make(true)};
    return both;
}

/// The places of the corners of a mesh, and its triangles.
inline std::vector<float> meshPlaces(int columns, int rows) {
    std::vector<float> list;
    for (int y = 0; y <= rows; ++y)
        for (int x = 0; x <= columns; ++x) list.insert(list.end(), {float(x * (2. / columns) - 1), float(-(y * (2. / rows) - 1))});
    return list;
}
inline std::vector<uint16_t> meshOrder(int columns, int rows) {
    std::vector<uint16_t> list;
    for (int y = 0; y < rows; ++y)
        for (int x = 0; x < columns; ++x) {
            const auto a = uint16_t(x + (columns + 1) * y), b = uint16_t(a + columns + 1), c = uint16_t(b + 1), d = uint16_t(a + 1);
            list.insert(list.end(), {a, b, d, b, c, d});
        }
    return list;
}
}
