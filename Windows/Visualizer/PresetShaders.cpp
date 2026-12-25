// Makes the shaders of presets for the preset cache, for the modes MilkDrop Original, projectM and Butterchurn: compiled ones for
// Direct3D 11 (DXBC, the same for every graphics card), and for OpenGL ES the translated texts, which only the device itself can compile.
// PresetShaders.exe LIST TEXTURES OUT [JOBS]
// LIST has the path of a .milk file in each line. OUT gets shaders/<name>.dxbc and index.tsv with a line for each file and mode:
// SHA-256 of the file, the mode (0, 1, 2), whether it loads (0 no, 1 yes, 2 with a plain shader in place of a broken one), and the names
// of its shaders with a space between them. A warp shader of the original can have a second one, for corners without a place.
// It also gets gles/<SHA-256>.msg for each file that loads without a plain shader: what a projector gets from a computer (MSG1 in
// RendererABI.swift), with the file itself at its end. gles/<SHA-256>.1 and .2 have the results of the translator for the other modes,
// as MSG2 has them (Scene.hpp). A second run does only what is missing.
#include "Direct3D.hpp"
#include <iostream>
#include <set>
#include <thread>

using namespace milk;
using namespace milk::d3d;

static std::string read(const fs::path& path) {
    std::ifstream in(path,std::ios::binary);
    std::string bytes((std::istreambuf_iterator<char>(in)),{});
    if (bytes.empty()) throw std::runtime_error("Cannot read it");
    return bytes;
}
static std::string sha256(const std::string& bytes) {
    cache::Digest sum{};
    if (!cache::digest(bytes.data(),bytes.size(),sum)) throw std::runtime_error("No digest");
    std::string text;
    for (const auto byte : sum) { text += "0123456789abcdef"[byte >> 4]; text += "0123456789abcdef"[byte & 15]; }
    return text;
}

/// Checks presets without a picture: the equations, and whether both shaders are their own (`md_show`).
struct Checker {
    std::unique_ptr<void,decltype(&md_destroy)> engine{nullptr,md_destroy};
    Checker() {
        MDResources none{};
        none.indices = [](void*, int32_t, const uint32_t*, int32_t) {};
        none.noise = [](void*, int32_t, const uint8_t*, int32_t, int32_t) {};
        engine.reset(md_create(123,32768,&none));
        if (!engine) throw std::runtime_error("No engine");
    }
};

/// Both shaders for OpenGL ES and the preset, or nothing when a part is larger than `md_compile` allows.
static std::string translated(const std::string& milk) {
    struct Stage { std::string text; std::vector<std::string> images; } stages[2];
    const MDCompiler compiler{
        stages,
        [](void* p, int32_t stage, const char* text) -> int32_t {
            static_cast<Stage*>(p)[stage] = {text,{}};
            return 1;
        },
        [](void* p, int32_t stage, int32_t, const char* name) -> uint64_t {
            static_cast<Stage*>(p)[stage].images.push_back(name);
            return 1ull << 32 | 1;
        },
        nullptr
    };
    const std::unique_ptr<void,decltype(&md_release_preset)> preset(
        md_compile(reinterpret_cast<const uint8_t*>(milk.data()),static_cast<int32_t>(milk.size()),MD_GLES,&compiler),md_release_preset);
    if (!preset) return {};
    std::string out("MSG1",5);
    for (const auto& [text,images] : stages) {
        if (text.rfind("#version 300 es",0) != 0 || text.size() > 524288 || images.size() > 16) return {};
        for (int shift = 24; shift >= 0; shift -= 8) out += static_cast<char>(text.size() >> shift);
        out += text;
        char blur = 0;
        for (char level = 1; level <= 3; ++level) if (text.find("md_tex" + std::to_string(level) + "_") != std::string::npos) blur = level;
        out += blur;
        out += static_cast<char>(images.size());
        for (const auto& name : images) {
            if (name.empty() || name.size() > 80 || name.find_first_not_of("abcdefghijklmnopqrstuvwxyz0123456789_") != std::string::npos) return {};
            out += static_cast<char>(name.size());
            out += name;
        }
    }
    out += milk;
    return out.size() > 1048576 ? std::string() : out;
}

/// Results of the translator as MSG2 has them, in the order of their digests.
static std::string packed(const hlsl::Results& results) {
    std::string out;
    const auto number = [&](uint64_t value, int count) { while (count--) out += static_cast<char>(value >> (count * 8)); };
    for (const auto& [digest,text] : std::map<uint64_t,std::string>(results.begin(),results.end())) {
        number(digest,8);
        number(text.size(),4);
        out += text;
    }
    return out;
}
static void write(const fs::path& path, const std::string& bytes) {
    std::ofstream file(path,std::ios::binary);
    file.write(bytes.data(),static_cast<std::streamsize>(bytes.size()));
    if (!file.flush()) throw std::runtime_error("Cannot write the texts");
}

int wmain(int argc, wchar_t** argv) try {
    if (argc < 4) { std::cerr << "PresetShaders LIST TEXTURES OUT [JOBS]\n"; return 2; }
    check(CoInitializeEx(nullptr,COINIT_MULTITHREADED));
    // The computer stays usable while the compiler works for minutes.
    SetPriorityClass(GetCurrentProcess(),BELOW_NORMAL_PRIORITY_CLASS);
    const fs::path out = argv[3], shaders = out / "shaders", texts = out / "gles";
    const int jobs = argc > 4 ? std::clamp(_wtoi(argv[4]),1,64) : 4;
    fs::create_directories(shaders);
    fs::create_directories(texts);
    cache::configure(shaders.c_str());

    std::set<std::string> known;
    {
        std::ifstream last(out / "index.tsv");
        for (std::string line; std::getline(last,line);) known.insert(line.substr(0,66));
    }
    std::vector<fs::path> files;
    std::ifstream list(argv[1]);
    for (std::string line; std::getline(list,line);) if (!line.empty()) files.push_back(fs::u8path(line));

    Device device;
    device.create();
    Textures textures;
    textures.add(argv[2]);
    std::ofstream index(out / "index.tsv",std::ios::app);
    std::mutex lock;
    std::atomic<size_t> next{0};
    size_t done = 0, made = 0, failed = 0;
    int mode = 0;
    const auto work = [&] {
        CoInitializeEx(nullptr,COINIT_MULTITHREADED);
        const Checker checker;
        for (size_t i; (i = next++) < files.size();) {
            std::string line, error;
            try {
                const auto milk = read(files[i]);
                const auto id = sha256(milk), key = id + "\t" + std::to_string(mode);
                {
                    std::lock_guard guard(lock);
                    if (!known.insert(key).second) { ++done; continue; }
                }
                Compiled preset(device.device.Get());
                preset.shaders.directories = textures;
                hlsl::Results results;
                hlsl::use(nullptr,&results);
                const bool loaded = preset.load(files[i],MD_D3D);
                hlsl::use(nullptr);
                const int result = loaded ? md_show(checker.engine.get(),preset.data.get(),0) : 0;
                const auto text = mode ? packed(results) : result == 1 ? translated(milk) : "";
                if (!text.empty()) write(texts / (id + (mode ? "." + std::to_string(mode) : ".msg")),text);
                std::string names;
                const auto add = [&](const std::string& name) { if (!name.empty()) names += (names.empty() ? "" : " ") + name; };
                if (result) {
                    auto& all = preset.shaders;
                    for (int stage : {MD_WARP,MD_COMP}) {
                        add(all.passes[stage].library);
                        add(all.layers.stages[stage].code.library);
                        add(all.churn.stages[stage].code.library);
                    }
                    if (const auto& other = all.passes[MD_WARP].missingSource; !other.empty()) {
                        const cache::Entry entry(other.c_str());
                        try { all.make(other.c_str(),entry); add(entry.file.filename().string()); } catch (const std::exception&) {}
                    }
                }
                line = key + "\t" + std::to_string(result) + "\t" + names + "\n";
            } catch (const std::exception& e) { error = e.what(); }
            std::lock_guard guard(lock);
            if (line.empty()) { ++failed; std::cerr << files[i].u8string() << ": " << error << '\n'; }
            else { index << line << std::flush; ++made; }
            if (++done % 100 == 0) std::cout << done << " of " << files.size() * 3 << std::endl;
        }
    };
    for (; mode < 3; ++mode) {
        md_set_compat(mode); // for the whole program
        next = 0;
        std::vector<std::thread> threads;
        for (int i = 0; i < jobs; ++i) threads.emplace_back(work);
        for (auto& thread : threads) thread.join();
    }
    std::cout << made << " new, " << failed << " without an answer, " << files.size() << " files" << std::endl;
    return failed ? 1 : 0;
} catch (const std::exception& e) { std::cerr << e.what() << '\n'; return 1; }
