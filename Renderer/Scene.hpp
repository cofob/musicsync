#pragma once
#include "MilkDropABI.h"
#include <algorithm>
#include <array>
#include <chrono>
#include <cstdint>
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
public:
    void add(const fs::path& directory) {
        std::error_code ec;
        for (auto& entry : fs::directory_iterator(directory, ec)) {
            if (entry.is_symlink(ec) || !entry.is_regular_file(ec)) continue;
            const auto& file = entry.path();
            auto ext = lower(file.extension().string());
            if (ext == ".png" || ext == ".jpg" || ext == ".jpeg" || ext == ".bmp" || ext == ".dds" || ext == ".tga")
                files[lower(file.stem().string())] = file;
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
            return picked[name] = choices[std::random_device{}() % choices.size()];
        }
        auto it = files.find(name);
        if (it == files.end()) it = files.find("clouds2");
        return it == files.end() ? fs::path{} : it->second;
    }
};

// No C++ exception may unwind through Swift. Remember a failed upload or
// draw and report it back on the C++ side after the callback returns.
struct Guard {
    std::exception_ptr error;
    template<class Fn> void call(Fn&& op) noexcept {
        if (error) return;
        try { op(); }
        catch (...) { error = std::current_exception(); }
    }
    void check() {
        if (error) std::rethrow_exception(std::exchange(error, nullptr));
    }
};

template<class Programs>
struct Preset : Guard {
    Programs shaders;
    std::unique_ptr<void, decltype(&md_release_preset)> data{nullptr, md_release_preset};
    template<class... Args>
    explicit Preset(Args&&... args) : shaders(std::forward<Args>(args)...) {}

    bool load(const fs::path& path, int api) {
        std::ifstream file(path, std::ios::binary | std::ios::ate);
        auto length = file.tellg();
        if (length <= 0 || length > 1024 * 1024) return false;
        std::vector<uint8_t> bytes(static_cast<size_t>(length));
        file.seekg(0);
        if (!file.read(reinterpret_cast<char*>(bytes.data()), length)) return false;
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
            }
        };
        data.reset(md_compile(bytes.data(), static_cast<int32_t>(bytes.size()), api, &compiler));
        check();
        return data != nullptr;
    }
};

template<class GPU, class Programs>
class Scene : Guard {
    using Library = Preset<Programs>;
    std::unique_ptr<void, decltype(&md_destroy)> renderer{nullptr, md_destroy};
    std::unique_ptr<Library> current, previous;
    GPU& gpu;
    bool composing = false;
public:
    explicit Scene(GPU& device) : gpu(device) {}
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
            }
        };
        renderer.reset(md_create(seed, memoryKiB, &resources));
        check();
        if (!renderer) throw std::runtime_error("MilkDrop engine ABI mismatch");
    }

    int show(std::unique_ptr<Library> preset, double blend) {
        if (!preset || !preset->data) return 0;
        int result = md_show(renderer.get(), preset->data.get(), blend);
        if (result) {
            previous = blend > 0 ? std::move(current) : nullptr;
            current = std::move(preset);
            current->data.reset();
        }
        return result;
    }

    bool active() const { return current != nullptr; }
    void title(const uint8_t* rgba, int w, int h, double seconds) {
        gpu.setTitle(rgba,w,h);
        md_title(renderer.get(),rgba ? seconds : 0);
    }
    void drawTitle(const float* vertices, const uint16_t* indices, int count, float opacity, bool feedback) {
        // Use the ordinary textured geometry pass. Both platform text
        // rasterizers supply the top scanline first.
        std::array<float, 15*7*6*8> batch;
        if (count < 0 || count > int(batch.size()/8)) throw std::runtime_error("Invalid title mesh");
        for (int i=0; i<count; ++i) {
            const float* p = vertices + indices[i]*4;
            float* dst = batch.data() + i*8;
            dst[0]=p[0]; dst[1]=-p[1]; dst[2]=p[2]; dst[3]=1-p[3];
            std::fill_n(dst+4,4,opacity);
        }
        const MDDraw draw{MD_TRIANGLE,0,count,0,MD_CLAMP,0,0,1};
        gpu.geometry(batch.data(),count,&draw,1,!feedback,true);
    }
    bool classic(const float* stereo, int width, int height, double rate, double now, const MDClassic& config) {
        MDFrame output{};
        output.user = this;
        output.geometry = [](void* p, const void* vertices, int32_t count, const MDDraw* draws, int32_t drawCount) {
            auto& s = *static_cast<Scene*>(p);
            s.call([&] { s.gpu.geometry(vertices, count, draws, drawCount, true); });
        };
        gpu.beginClassic(width,height);
        int result = md_classic(renderer.get(), stereo, width, height, rate, now, &config, &output);
        check();
        if (result) gpu.finish(now);
        return result != 0;
    }
    // Projector output takes 2048 stereo frames, desktop takes 1024.
    bool render(const float* stereo, int width, int height, double rate, double now, bool projector = false) {
        if (!current) return false;
        composing = false;
        const MDFrame output{
            this,
            [](void* p, int32_t stage, int32_t old, int32_t wrap, const float* vertices, int32_t count, const void* uniforms) {
                auto& s = *static_cast<Scene*>(p);
                s.call([&] {
                    if (stage == MD_COMP && !s.composing) {
                        s.composing = true;
                        s.gpu.compose();
                    }
                    const auto& preset = old ? s.previous : s.current;
                    if (!preset) throw std::runtime_error("Expired MilkDrop shader");
                    s.gpu.mesh(preset->shaders, stage, wrap != 0, vertices, count, uniforms);
                });
            },
            [](void* p, int32_t level, float scale, float bias, float edge) {
                auto& s = *static_cast<Scene*>(p);
                s.call([&] { s.gpu.blur(level, scale, bias, edge); });
            },
            [](void* p, const void* vertices, int32_t count, const MDDraw* draws, int32_t drawCount) {
                auto& s = *static_cast<Scene*>(p);
                s.call([&] { s.gpu.geometry(vertices, count, draws, drawCount); });
            },
            [](void* p, const float* vertices, const uint16_t* indices, int32_t count, float opacity, int32_t feedback) {
                auto& s = *static_cast<Scene*>(p);
                s.call([&] { s.drawTitle(vertices,indices,count,opacity,feedback != 0); });
            }
        };
        gpu.begin(width, height);
        auto draw = projector ? md_render_projector : md_render;
        int result = draw(renderer.get(), stereo, width, height, rate, now, &output);
        check();
        if (result != 2) previous.reset();
        if (result) gpu.finish(now);
        return result != 0;
    }
};

struct Dimensions { int w, h; };
inline Dimensions blurSize(int w, int h, int level, bool horizontal) {
    // Match Blur.swift's alignment and two-pass pyramid.
    const int divisor = level == 0 ? (horizontal ? 2 : 4) : (level == 1 ? 8 : 16);
    return {16 * ((std::max(16, w / divisor) + 3) / 16),
             4 * ((std::max(16, h / divisor) + 3) / 4)};
}
}
