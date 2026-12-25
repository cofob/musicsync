#pragma once
#include "HLSLParser/Translate.hpp"
#include "MilkDropABI.h"
#include <algorithm>
#include <array>
#include <chrono>
#include <cstdint>
#include <cstring>
#include <exception>
#include <filesystem>
#include <fstream>
#include <map>
#include <memory>
#include <random>
#include <stdexcept>
#include <string>
#include <utility>
#include <vector>

namespace milk {
namespace fs = std::filesystem;
constexpr int textureCount = 25; // main, blur x 3, noise x 5, and 16 user textures

/// The vertices of shapes, waves and other draws, and the indices of those of MD_FAN.
struct Corners {
    const void* vertices;
    int count;
    const uint32_t* indices = nullptr;
    int indexCount = 0;
};

#if defined(__cpp_exceptions)
[[noreturn]] inline void fail(const std::string& message) { throw std::runtime_error(message); }
#else
/// The web library has no exceptions. Its host shows the message and does not use the module again.
extern "C" [[noreturn]] void md_host_fail(const char* message, int32_t length);
[[noreturn]] inline void fail(const std::string& message) { md_host_fail(message.data(), int32_t(message.size())); }
#endif

inline double seconds() {
    using namespace std::chrono;
    return duration<double>(steady_clock::now().time_since_epoch()).count();
}

inline std::string lower(std::string value) {
    for (char& c : value) if (c >= 'A' && c <= 'Z') c += 'a' - 'A';
    return value;
}

// Only names enumerated from an asset folder can be sampled. A sampler name
// never becomes a path. Random picks are shared by both passes of a preset.
class Textures {
    std::map<std::string, fs::path> files;
    std::map<std::string, fs::path> picked;
    /// The names of `files` in the order of the folders.
    std::vector<std::string> listed;
    void put(const std::string& name, const fs::path& file) {
        if (files.insert_or_assign(name, file).second) listed.push_back(name);
    }
public:
    bool referenceMode = false;
    /// Of the engine, in the reference mode.
    uint32_t referenceSeed = 1;
    /// The image with this name and no other, for projectM's mode.
    fs::path find(const std::string& name) const {
        const auto it = files.find(lower(name));
        return it == files.end() ? fs::path{} : it->second;
    }
    /// The image for a sampler of butterchurn, which looks for the exact name, with its `fw_` or `fc_`, while its images have small letters.
    fs::path exact(const std::string& name) const {
        const bool hasPrefix = name.size() > 3 && name[2] == '_' && (name[0] == 'f' || name[0] == 'p') && (name[1] == 'w' || name[1] == 'c');
        return hasPrefix || name != lower(name) ? fs::path{} : find(name);
    }
    /// Any image whose name starts with `prefix`. A comparison with projectM gets the first one of the folder, as projectM does.
    fs::path pick(const std::string& prefix) const {
        std::vector<fs::path> choices;
        for (const auto& name : listed) if (name.compare(0, prefix.size(), prefix) == 0) choices.push_back(files.at(name));
        if (choices.empty()) return {};
        return choices[referenceMode ? 0 : std::random_device{}() % choices.size()];
    }
    /// An image without a folder. The loader of the programs gets `file`.
    void add(const std::string& name, const fs::path& file) { put(lower(name), file); }
    void add(const fs::path& directory) {
        std::error_code ec;
        for (auto& entry : fs::directory_iterator(directory, ec)) {
            if (entry.is_symlink(ec) || !entry.is_regular_file(ec)) continue;
            const auto& file = entry.path();
            auto ext = lower(file.extension().string());
            if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".dds" || ext == ".tga")
                put(lower(file.stem().string()), file);
        }
    }

    fs::path resolve(std::string name) {
        name = lower(name);
        if (auto match = picked.find(name); match != picked.end()) return match->second;
        if (name.size() >= 6 && name.compare(0, 4, "rand") == 0 &&
            std::isdigit(static_cast<unsigned char>(name[4])) && std::isdigit(static_cast<unsigned char>(name[5])) &&
            (name.size() == 6 || name[6] == '_')) {
            std::string prefix = name.size() == 6 ? "" : name.substr(7);
            std::vector<fs::path> choices;
            for (auto& entry : files)
                if (entry.first.compare(0, prefix.size(), prefix) == 0) choices.push_back(entry.second);
            if (choices.empty()) return {};
            // In the order in which Windows lists a folder. The reference build of the original starts the C
            // generator with 500 + the number of the image, as RandomStreams.swift does for Metal.
            auto key = [](const fs::path& file) {
                auto name = file.filename().string();
                for (char& c : name) if (c >= 'a' && c <= 'z') c += 'A' - 'a';
                return name;
            };
            std::sort(choices.begin(), choices.end(), [&](auto& a, auto& b) { return key(a) < key(b); });
            const uint32_t seed = (referenceSeed - 1) * 1000003u + 500 + (name[4] - '0') * 10 + (name[5] - '0');
            const size_t index = (referenceMode ? (seed * 214013u + 2531011u) >> 16 & 0x7fff : std::random_device{}()) % choices.size();
            return picked[name] = choices[index];
        }
        auto it = files.find(name);
        // The original draws a preset without its image from old registers (ConstantRegisters.swift). A picture looks better.
        if (it == files.end() && !referenceMode) it = files.find("clouds2");
        return it == files.end() ? fs::path{} : it->second;
    }
};

// No C++ exception may unwind through Swift. Remember a failed upload or
// draw and report it back on the C++ side after the callback returns.
struct Guard {
#if defined(__cpp_exceptions)
    std::exception_ptr error;
    template<class Fn> void call(Fn&& op) noexcept {
        if (error) return;
        try { op(); }
        catch (...) { error = std::current_exception(); }
    }
    void check() {
        if (error) std::rethrow_exception(std::exchange(error, nullptr));
    }
#else
    template<class Fn> void call(Fn&& op) { op(); }
    void check() {}
#endif
};

template<class Programs>
struct Preset : Guard {
    Programs shaders;
    // Names the preset in frames computed on another computer.
    uint64_t id = 0;
    std::unique_ptr<void, decltype(&md_release_preset)> data{nullptr, md_release_preset};
    template<class... Args>
    explicit Preset(Args&&... args) : shaders(std::forward<Args>(args)...) {}

    bool load(const fs::path& path, int api) {
        std::ifstream file(path, std::ios::binary | std::ios::ate);
        auto length = file.tellg();
        if (length <= 0 || length > 4 * 1024 * 1024) return false;
        std::vector<uint8_t> bytes(static_cast<size_t>(length));
        file.seekg(0);
        if (!file.read(reinterpret_cast<char*>(bytes.data()), length)) return false;
        return load(bytes.data(), bytes.size(), api);
    }

    /// The bytes of a .milk file, or for OpenGL ES what the preset cache has: "MSG1" (RendererABI.swift), and before it "MSG2" with the results
    /// of the translator for the other modes. Each has its digest (8 bytes), its length (4 bytes, the high one first) and its text. One
    /// without a text ends them.
    bool load(const uint8_t* bytes, size_t length, int api) {
        start(bytes, length, api);
        return finish();
    }

    /// Starts to compile both stages at the same time, so each gets a yes before the compiler has an answer. `finish` waits for it.
    void start(const uint8_t* bytes, size_t length, int api) {
        known.clear();
        constexpr char mark[] = "MSG2";
        if (length > sizeof(mark) && !std::memcmp(bytes, mark, sizeof(mark))) {
            const uint8_t* const end = bytes + length;
            bytes += sizeof(mark);
            const auto number = [&](int count) {
                uint64_t value = 0;
                while (count--) value = value << 8 | *bytes++;
                return value;
            };
            for (size_t size = 1; size;) {
                if (end - bytes < 12) { bytes = end; break; }
                const uint64_t digest = number(8);
                size = size_t(number(4));
                if (size > size_t(end - bytes)) { bytes = end; break; }
                if (size) known[digest].assign(reinterpret_cast<const char*>(bytes), size);
                bytes += size;
            }
            length = size_t(end - bytes);
        }
        source.assign(bytes, bytes + length);
        language = api;
        translate(true);
    }

    bool finish() {
        // When a yes was wrong, the second attempt waits for the answers, and `md_compile` can try other texts.
        if (!shaders.finish()) {
            translate(false);
            shaders.finish();
        }
        source = {};
        known = {};
        return data != nullptr;
    }

private:
    std::vector<uint8_t> source;
    hlsl::Results known;
    int language = 0;

    static auto layerCompiler() -> decltype(MDCompiler::layer) {
        if constexpr (Programs::hasLayers)
            return [](void* p, int32_t stage, const MDLayerShader* shader) -> int32_t {
                auto& preset = *static_cast<Preset*>(p);
                bool ok = false;
                preset.call([&] { ok = preset.shaders.layer(stage, *shader); });
                return ok ? 1 : 0;
            };
        else return nullptr;
    }

    void translate(bool later) {
        const MDCompiler compiler{
            this,
            [](void* p, int32_t stage, const char* text) -> int32_t {
                auto& preset = *static_cast<Preset*>(p);
                bool ok = false;
                preset.call([&] { ok = preset.shaders.compile(stage, text); });
                return ok ? 1 : 0;
            },
            [](void* p, int32_t stage, int32_t slot, const char* name) -> uint64_t {
                auto& preset = *static_cast<Preset*>(p);
                uint64_t result = 0;
                preset.call([&] { result = preset.shaders.texture(stage, slot, name); });
                return result;
            },
            layerCompiler()
        };
        shaders.later = later;
        if (!known.empty()) hlsl::use(&known);
        data.reset(md_compile(source.data(), static_cast<int32_t>(source.size()), language, &compiler));
        if (!known.empty()) hlsl::use(nullptr);
        check();
    }
};

struct Dimensions { int w, h; };

// Effect steps per second, and the most of them drawn for one picture. 0: one step per picture.
struct Pace { double rate = 0; int drawn = 4; };

template<class GPU, class Programs>
class Scene : Guard {
    using Library = Preset<Programs>;
    std::unique_ptr<void, decltype(&md_destroy)> renderer{nullptr, md_destroy};
    std::unique_ptr<Library> current, previous;
    GPU& gpu;
    bool composing = false;
    // The presets of the frame being drawn, new and old.
    const Library* shown[2]{};
    bool remote = false, titled = true;
    // Of a frame whose first pass has yet to come. An invalid packet then leaves the last picture alone.
    Dimensions starting{}, size{};
    void begin() {
        if (starting.w) gpu.begin(starting.w, starting.h);
        starting = {};
    }

    // A sender does not know the sizes of the textures on this device.
    static void fillSizes(const Library& preset, int stage, const void* uniforms, std::array<uint8_t, MD_UNIFORM_BYTES>& out) {
        std::copy_n(static_cast<const uint8_t*>(uniforms), out.size(), out.begin());
        for (int i = MD_FIRST_USER_TEXTURE; i < textureCount; ++i)
            if (const auto& image = preset.shaders.passes[stage].assets[i]) {
                const auto [width, height] = Programs::size(*image);
                const float w = float(std::max(1, width)), h = float(std::max(1, height)), size[]{w, h, 1 / w, 1 / h};
                std::copy_n(reinterpret_cast<const uint8_t*>(size), sizeof(size),
                            out.begin() + MD_USER_TEXSIZE_OFFSET + (i - MD_FIRST_USER_TEXTURE) * sizeof(size));
            }
    }
public:
    explicit Scene(GPU& device) : gpu(device) {}
#ifdef MILKDROP_CAPTURE_TELEMETRY
    std::ostream* captureUniforms = nullptr;
#endif
    /// For pictures that are compared with the original: its start, its random numbers and its choice of images.
    void referenceSetup(int width, int height, double fps) { md_reference_setup(renderer.get(),width,height,fps); }
    void initialize(uint32_t seed, uint32_t memoryKiB) {
        const MDResources resources{
            this,
            [](void* p, int32_t slot, const uint8_t* rgba, int32_t size, int32_t depth) {
                auto& s = *static_cast<Scene*>(p);
                s.call([&] { s.gpu.noise(slot, rgba, size, depth); });
            },
            [](void* p, int32_t stage, const uint32_t* indices, int32_t count) {
                auto& s = *static_cast<Scene*>(p);
                s.call([&] { s.gpu.indices(stage, indices, count); });
            },
            GPU::coarse()
        };
        renderer.reset(md_create(seed, memoryKiB, &resources));
        check();
        if (!renderer) fail("MilkDrop engine ABI mismatch");
    }

    // keep: another computer blends. Hold the old preset for its frames and do not blend here.
    int show(std::unique_ptr<Library> preset, double blend, bool keep = false) {
        if (!preset || !preset->data) return 0;
        int result = md_show(renderer.get(), preset->data.get(), keep ? 0 : blend);
        if (result) {
            if constexpr (Programs::hasLayers) if (current) preset->shaders.follow(current->shaders);
            previous = keep || blend > 0 ? std::move(current) : nullptr;
            current = std::move(preset);
            current->data.reset();
        }
        return result;
    }

    bool active() const { return current != nullptr; }
    /// The pictures of the last steps are gone, so the next picture gets a step of its own.
    void forget() { size = {}; }
    void title(const uint8_t* rgba, int w, int h, double seconds) {
        gpu.setTitle(rgba,w,h);
        md_title(renderer.get(),rgba ? seconds : 0);
    }
    void drawTitle(const float* vertices, const uint16_t* indices, int count, float opacity, bool feedback) {
        // Use the ordinary textured geometry pass. Both platform text
        // rasterizers supply the top scanline first.
        std::array<float, 15*7*6*8> batch;
        if (count < 0 || count > int(batch.size()/8)) fail("Invalid title mesh");
        for (int i=0; i<count; ++i) {
            const float* p = vertices + indices[i]*4;
            float* dst = batch.data() + i*8;
            dst[0]=p[0]; dst[1]=-p[1]; dst[2]=p[2]; dst[3]=1-p[3];
            std::fill_n(dst+4,4,opacity);
        }
        const MDDraw draw{MD_TRIANGLE,0,count,0,MD_CLAMP,0,0,1};
        gpu.geometry({batch.data(),count},&draw,1,!feedback,true);
    }
    bool classic(const float* stereo, int width, int height, double rate, double now, const MDClassic& config) {
        MDFrame output{};
        output.user = this;
        output.geometry = [](void* p, const void* vertices, int32_t count, const uint32_t* indices, int32_t indexCount, const MDDraw* draws, int32_t drawCount) {
            auto& s = *static_cast<Scene*>(p);
            s.call([&] { s.gpu.geometry({vertices, count, indices, indexCount}, draws, drawCount, true); });
        };
        gpu.beginClassic(width,height);
        int result = md_classic(renderer.get(), stereo, width, height, rate, now, &config, &output);
        check();
        if (result) gpu.finish(now);
        return result != 0;
    }
    // One step from 1024 stereo frames.
    bool render(const float* stereo, int width, int height, double rate, double now) {
        return render(width, height, now, 1, [&](const MDFrame& output) {
            return md_render(renderer.get(), stereo, width, height, rate, now, &output);
        });
    }
    // The steps due at `now` from 2048 stereo frames.
    bool render(const float* stereo, int width, int height, double rate, double now, Pace pace) {
        // Pictures of another size cannot mix.
        const bool same = size.w == width && size.h == height;
        MDPace steps{pace.rate, pace.drawn, GPU::mixes && same ? 1 : 0, 1};
        return render(width, height, now, steps.phase, [&](const MDFrame& output) {
            pacing = &steps;
            const int result = md_render_steps(renderer.get(), stereo, width, height, rate, now, &steps, &output);
            pacing = nullptr;
            return result;
        });
    }

    // Draws a frame that another computer computed. 0: invalid, or its presets are not the ones here. The last
    // picture then stays. caption names the current title picture.
    bool replay(const uint8_t* packet, int length, int width, int height, uint32_t caption, double now) {
        MDSceneInfo info;
        if (!md_scene_info(packet, length, &info)) return false;
        auto find = [&](uint64_t id) -> const Library* {
            for (const auto& preset : {current.get(), previous.get()}) if (preset && id && preset->id == id) return preset;
            return nullptr;
        };
        shown[0] = find(info.current);
        shown[1] = find(info.old);
        if (!shown[0] || (info.old && !shown[1])) return false;
        remote = true;
        titled = info.title == caption;
        const auto output = callbacks();
        starting = size = {width, height};
        int result = md_scene_draw(packet, length, width, height, &output);
        remote = false;
        check();
        // Frames of the old preset can still arrive until the new one is alone.
        if (result == 1 && shown[0] == current.get()) previous.reset();
        if (result) gpu.finish(now);
        return result != 0;
    }

private:
    const MDPace* pacing = nullptr;

    template<class Draw>
    bool render(int width, int height, double now, const double& phase, Draw&& draw) {
        if (!current) return false;
        shown[0] = current.get();
        shown[1] = previous.get();
        starting = size = {width, height};
        remote = false;
        titled = true;
        const auto output = callbacks();
        const int result = draw(output);
        check();
        if (result == 1) previous.reset();
        if (result) gpu.finish(now, phase);
        return result != 0;
    }

    static auto drawLayers() -> decltype(MDFrame::layers) {
        if constexpr (Programs::hasLayers)
            return [](void* p, const MDLayers* frame) {
                auto& s = *static_cast<Scene*>(p);
                s.call([&] {
                    auto* preset = frame->old ? s.previous.get() : s.current.get();
                    if (!preset) fail("Expired MilkDrop preset");
                    s.gpu.layers(preset->shaders, !frame->old && s.previous ? &s.previous->shaders : nullptr, *frame, s.size.w, s.size.h, s.pacing && s.pacing->mixes);
                });
            };
        else return nullptr;
    }

    MDFrame callbacks() {
        composing = false;
        return MDFrame{
            this,
            [](void* p, int32_t stage, int32_t old, int32_t wrap, int32_t last, const float* vertices, int32_t count, const void* uniforms) {
                auto& s = *static_cast<Scene*>(p);
                s.call([&] {
#ifdef MILKDROP_CAPTURE_TELEMETRY
                    if (s.captureUniforms && stage == MD_WARP && !old) {
                        const auto* u = static_cast<const float*>(uniforms);
                        auto& log = *s.captureUniforms;
                        log << u[10] << '\t' << u[8] << '\t' << u[9];
                        for (int i : {12,13,14,16,17,18}) log << '\t' << u[i];
                        for (int i=20;i<52;++i) log << '\t' << u[i];
                        log << '\n';
                    }
#endif
                    s.begin();
                    if (stage == MD_COMP && !s.composing) {
                        s.composing = true;
                        s.gpu.compose(s.pacing && s.pacing->mixes);
                    }
                    const auto* preset = s.shown[old ? 1 : 0];
                    if (!preset) fail("Expired MilkDrop shader");
                    std::array<uint8_t, MD_UNIFORM_BYTES> filled;
                    if (s.remote) {
                        fillSizes(*preset, stage, uniforms, filled);
                        uniforms = filled.data();
                    }
                    s.gpu.mesh(preset->shaders, stage, old == 2, wrap != 0, last != 0, vertices, count, uniforms);
                });
            },
            [](void* p, int32_t level, float scale, float bias, float edge) {
                auto& s = *static_cast<Scene*>(p);
                s.call([&] { s.gpu.blur(level, scale, bias, edge); });
            },
            [](void* p, const void* vertices, int32_t count, const uint32_t* indices, int32_t indexCount, const MDDraw* draws, int32_t drawCount) {
                auto& s = *static_cast<Scene*>(p);
                s.call([&] { s.gpu.geometry({vertices, count, indices, indexCount}, draws, drawCount); });
            },
            [](void* p, const float* vertices, const uint16_t* indices, int32_t count, float opacity, int32_t feedback) {
                auto& s = *static_cast<Scene*>(p);
                if (s.titled) s.call([&] { s.drawTitle(vertices,indices,count,opacity,feedback != 0); });
            },
            [](void* p, const void* vertices, int32_t count, const uint32_t* indices, int32_t indexCount, const MDDraw* draws, int32_t drawCount) {
                auto& s = *static_cast<Scene*>(p);
                s.call([&] {
                    s.begin();
                    s.gpu.vectors({vertices, count, indices, indexCount}, draws, drawCount);
                });
            },
            [](void* p) {
                auto& s = *static_cast<Scene*>(p);
                s.starting = s.size;
            },
            drawLayers()
        };
    }
};

/// Calls `upload(level, width, height, bytes)` for the smaller levels of an RGBA image. As Direct3D 9's D3DX: the mean of
/// four pixels, without the last row or column of an odd size. GPUs make other levels of such sizes.
/// D3DX rounds a half up. MilkDrop leaves the levels of its noise to the driver, which rounds a half down, except 15.5,
/// 31.5 … 111.5. The smallest levels would otherwise be off by 2 of 255.
/// For images of one row or column D3DX calculates in 32-bit floats, and their errors turn some of the halves down.
template <class Upload>
void eachMipLevel(const uint8_t* bytes, int w, int h, bool noise, Upload upload) {
    std::vector<uint8_t> level;
    for (int i = 1; w > 1 || h > 1; ++i) {
        const int nw = std::max(1, w / 2), nh = std::max(1, h / 2), right = w > 1 ? 4 : 0, down = h > 1 ? w * 4 : 0;
        std::vector<uint8_t> next(size_t(nw) * nh * 4);
        for (int y = 0; y < nh; ++y)
            for (int x = 0; x < nw; ++x) {
                const uint8_t* p = bytes + size_t(y * (h > 1 ? 2 : 1)) * w * 4 + x * (w > 1 ? 8 : 4);
                for (int c = 0; c < 4; ++c) {
                    if (!noise && (w == 1 || h == 1)) {
                        constexpr float part = 1.f / 255;
                        float sum = p[c] * part;
                        for (const int at : {c + right, c + down, c + down + right}) {
                            const float value = p[at] * part;
                            sum += value;
                        }
                        next[(size_t(y) * nw + x) * 4 + c] = uint8_t(double(sum) * .25 * 255 + .5);
                        continue;
                    }
                    const int sum = p[c] + p[c + right] + p[c + down] + p[c + down + right];
                    const bool down1 = noise && (sum >= 508 || sum % 64 != 62);
                    next[(size_t(y) * nw + x) * 4 + c] = uint8_t((sum + (down1 ? 1 : 2)) / 4);
                }
            }
        level.swap(next);
        bytes = level.data();
        w = nw;
        h = nh;
        upload(i, w, h, bytes);
    }
}

// What a blur pass adds to the uv: one source texel, across only in the
// vertical pass. Then the half pixel, in clip space, by which its quad lies
// right and down: Direct3D 9 has the pixel centers on whole coordinates. Each
// pass turns the image upside down. GPUs round the weights of a texel and the
// one below it differently, so ours turn it too.
struct BlurShift { float x, y, edgeX, edgeY; };
inline BlurShift blurShift(int sourceW, int sourceH, int w, int h, bool horizontal) {
    return {1.f/sourceW, horizontal ? 1.f/sourceH : 0, 1.f/w, 1.f/h};
}
// Weights and distances of the pairs of samples, horizontal and vertical (the
// two distances last). MilkDrop computes them in 32 bits from the same table.
struct BlurWeights { float weights[8], scale; };
inline constexpr float blurTable[8]{4, 3.8f, 3.5f, 2.9f, 1.9f, 1.2f, .7f, .3f};
inline constexpr std::array<BlurWeights, 2> blurWeights = [] {
    const auto& w = blurTable;
    const float a = w[0] + w[1], b = w[2] + w[3], c = w[4] + w[5], d = w[6] + w[7];
    const float inner = w[0] + w[1] + w[2] + w[3], outer = w[4] + w[5] + w[6] + w[7];
    BlurWeights h{{a, b, c, d, 2 * w[1] / a, 2 + 2 * w[3] / b, 4 + 2 * w[5] / c, 6 + 2 * w[7] / d}, .5f / (a + b + c + d)};
    BlurWeights v{{inner, outer, 0, 0, 0, 0, 2 * ((w[2] + w[3]) / inner), 2 + 2 * ((w[6] + w[7]) / outer)}, 1 / ((inner + outer) * 2)};
    return std::array{h, v};
}();
inline Dimensions blurSize(int w, int h, int level, bool horizontal) {
    // Match Blur.swift's alignment and two-pass pyramid.
    const int divisor = level == 0 ? (horizontal ? 2 : 4) : (level == 1 ? 8 : 16);
    return {16 * ((std::max(16, w / divisor) + 3) / 16),
             4 * ((std::max(16, h / divisor) + 3) / 4)};
}
}
