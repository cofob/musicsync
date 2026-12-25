#pragma once
#include "Scene.hpp"
#include <cmath>
#include <iostream>
#include <sstream>
#include <set>

namespace milk::corpus {
constexpr int W = 256, H = 192, samples = 1024, hop = 735;
using Pixels = std::vector<uint8_t>;

// A capture stops when a preset's own shader is rejected, because that hides errors of the translator.
// With this variable it draws the fallback shaders.
inline bool allowsFallback() { return std::getenv("MILKDROP_ALLOW_FALLBACK") != nullptr; }

inline void telemetryHeader(std::ostream& out) {
    out.precision(9);
    out << "frame\ttime\tfps\tbass\tmid\ttreb\tbass_att\tmid_att\ttreb_att";
    for (int i=1;i<=32;++i) out << "\tq" << i;
    out << '\n';
}

struct Input {
    // previous: shown for the first `lead` frames, as another preset in the app. Then `preset` blends in for `blend` seconds.
    // next: replaces `preset` in the same way `gap` frames later, also before its blend ends.
    fs::path preset, out, previous, next;
    uint32_t seed = 1;
    int lead = 120, gap = 60;
    double blend = 2.7;
    std::set<int> keep;
    std::vector<fs::path> textures;
    std::ifstream audio;
    std::array<uint8_t, samples> window;
    template<class Char>
    Input(int argc, Char** argv) {
        if (argc < 4) throw std::runtime_error("Usage: capture preset outdir frame,frame,... [textures...]");
        preset = argv[1]; out = argv[2];
        std::basic_istringstream<Char> csv(argv[3]);
        std::basic_string<Char> part;
        while (std::getline(csv, part, Char(','))) {
            size_t end;
            int frame = std::stoi(part, &end);
            if (end != part.size() || frame < 1 || frame > 1024) throw std::runtime_error("Invalid frame number");
            keep.insert(frame);
        }
        if (keep.empty()) throw std::runtime_error("No frames requested");
        for (int i = 4; i < argc; ++i) textures.emplace_back(argv[i]);
        if (const char* path = std::getenv("MILKDROP_AUDIO_U8")) {
            audio.open(path, std::ios::binary);
            if (!audio) throw std::runtime_error("Cannot open test PCM");
        }
        if (const char* path = std::getenv("MILKDROP_PREVIOUS")) previous = path;
        if (const char* text = std::getenv("MILKDROP_SEED")) seed = uint32_t(std::atoi(text));
        if (const char* text = std::getenv("MILKDROP_LEAD")) lead = std::atoi(text);
        if (const char* path = std::getenv("MILKDROP_NEXT")) next = path;
        if (const char* text = std::getenv("MILKDROP_GAP")) gap = std::atoi(text);
        if (const char* text = std::getenv("MILKDROP_BLEND")) blend = std::atof(text);
        // Where the library does not find OriginalShaders.bin itself.
        if (const char* path = std::getenv("MILKDROP_ORIGINAL_SHADERS")) {
            static std::vector<char> table;
            std::ifstream file(path, std::ios::binary);
            table.assign(std::istreambuf_iterator<char>(file), {});
            if (!md_original_shaders(reinterpret_cast<const uint8_t*>(table.data()), intptr_t(table.size()))) throw std::runtime_error("Cannot open the original shaders");
        }
        if (const char* mode = std::getenv("MILKDROP_COMPAT")) md_set_compat(std::atoi(mode));
        window.fill(128);
        fs::create_directories(out);
    }
    void pcm(int frame, float* stereo) {
        if (audio.is_open()) {
            std::move(window.begin() + hop, window.end(), window.begin());
            if (!audio.read(reinterpret_cast<char*>(window.data() + samples - hop), hop))
                throw std::runtime_error("Test PCM ended before the requested frame");
        } else {
            for (int i=0; i<samples; ++i)
                window[i] = uint8_t(std::floor(128 + 100 * std::sin(double(frame * samples + i) * .05)));
        }
        for (int i=0; i<samples; ++i) stereo[2*i] = stereo[2*i+1] = (float(window[i]) - 128) / 128;
    }
    void save(int frame, const Pixels& pixels) const {
        std::ofstream file(out / (std::to_string(frame) + ".rgba"), std::ios::binary);
        if (!file.write(reinterpret_cast<const char*>(pixels.data()), pixels.size()))
            throw std::runtime_error("Cannot save frame");
    }
};

template<class Draw, class Read>
void capture(Input& input, Draw draw, Read read) {
    float pcm[2*samples];
    double elapsed = 0;
    for (int frame=0; frame<*input.keep.rbegin(); ++frame) {
        input.pcm(frame, pcm);
        auto start = seconds();
        draw(pcm, double(frame)/60);
        elapsed += seconds() - start;
        if (input.keep.find(frame+1) != input.keep.end()) input.save(frame+1, read());
    }
    std::cout << "mean synchronized frame ms: " << 1000*elapsed / *input.keep.rbegin() << '\n';
}

/// MILKDROP_SIZE=1024x768 sets the size of a capture. MILKDROP_BENCH=1920x1080x300 measures the speed in place of saving frames;
/// the GPU finishes each frame before the next one. A fourth number is the count of frames for one wait: when another program draws on
/// the screen, a phone lets single frames wait for the display, and the time of a frame is then a multiple of 16.7 ms.
struct Bench {
    int width = W, height = H, frames = 0, batch = 1;
    Bench() {
        if (const char* text = std::getenv("MILKDROP_SIZE")) std::sscanf(text,"%dx%d",&width,&height);
        if (const char* text = std::getenv("MILKDROP_BENCH")) std::sscanf(text,"%dx%dx%dx%d",&width,&height,&frames,&batch);
        batch = std::max(batch,1);
    }
    explicit operator bool() const { return frames > 0; }
    static constexpr int warmup = 60;
};

/// `load` prepares the preset, `submit` draws a frame, `finish` waits for the GPU. Prints milliseconds: `load`, `first` (the first
/// frame, where drivers often compile), and the median, the 95th percentile and the mean of the other frames; `submit` is the part of the CPU.
template<class Load, class Submit, class Finish>
void bench(Input& input, const Bench& b, Load load, Submit submit, Finish finish) {
    float pcm[2*samples];
    auto time = seconds();
    load();
    finish();
    const double loaded = 1000*(seconds() - time);
    double first = 0, sum = 0;
    std::vector<double> frames, parts;
    double started = 0;
    for (int frame = 0; frame < Bench::warmup + b.frames; ++frame) {
        if (input.audio.is_open() && input.audio.peek() == EOF) { input.audio.clear(); input.audio.seekg(0); }
        input.pcm(frame, pcm);
        time = seconds();
        const int at = frame - Bench::warmup;
        if (at < 0 || at % b.batch == 0) started = time;
        submit(pcm, double(frame)/60);
        const double submitted = 1000*(seconds() - time);
        if (at >= 0) parts.push_back(submitted);
        if (at >= 0 && at % b.batch != b.batch - 1) continue;
        finish();
        const double total = 1000*(seconds() - started);
        if (!frame) first = total;
        if (at >= 0) { frames.push_back(total / b.batch); sum += total / b.batch; }
    }
    std::sort(frames.begin(),frames.end());
    std::sort(parts.begin(),parts.end());
    std::printf("bench {\"load\": %.3f, \"first\": %.3f, \"median\": %.4f, \"p95\": %.4f, \"mean\": %.4f, \"submit\": %.4f}\n",loaded,first,
                frames[frames.size()/2],frames[frames.size()*95/100],sum/frames.size(),parts[parts.size()/2]);
}
}
