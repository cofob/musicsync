// Draws presets once with the engine on this device and once from packets of a second engine, and compares the
// pixels. The library needs the projector's mesh: build it with -Xswiftc -DPROJECTOR_GRID outside Android.
// Arguments: part, parts, presets, frames. Prints the median times of both ways.
#include "EGLCompiler.hpp"
#include <cmath>
#include <iostream>

using namespace milk;
namespace {
void require(bool ok, const char* message) { if (!ok) throw std::runtime_error(message); }
struct Side {
    gles::GPU gpu;
    gles::Engine scene{gpu};
    std::vector<double> times;
    explicit Side(uint32_t seed) { gpu.initialize(); scene.initialize(seed, 32768); }
    bool show(const fs::path& path, uint64_t id, double blend, bool keep) {
        // Any picture will do for a texture, but each must be there: the sender does not know which ones this device lacks, and the
        // constants of a shader without its texture are other ones, as in the original.
        auto preset = std::make_unique<gles::Compiled>([](const fs::path&) {
            auto image = std::make_shared<gles::Image>();
            std::vector<uint8_t> pixels(64 * 64 * 4);
            for (int i = 0; i < 64 * 64; ++i) for (int c = 0; c < 4; ++c) pixels[4*i+c] = uint8_t((i % 64) * (c + 1) * 3 + (i / 64) * (5 - c) * 2);
            image->initialize(64, 64, pixels.data());
            return image;
        });
        preset->shaders.directories.add("Sources/MilkDropKit/Resources/Textures");
        preset->shaders.directories.referenceMode = true;  // the same choice for `rand00` on both sides
        if (!preset->load(path, MD_GLES)) return false;
        preset->id = id;
        return scene.show(std::move(preset), blend, keep) == 1;
    }
    std::vector<uint8_t> pixels(int w, int h) {
        std::vector<uint8_t> out(size_t(w) * h * 4);
        glReadPixels(0, 0, w, h, GL_RGBA, GL_UNSIGNED_BYTE, out.data());
        return out;
    }
};
double median(std::vector<double> v) { std::sort(v.begin(), v.end()); return v.empty() ? 0 : v[v.size()/2] * 1000; }
}

int main(int argc, char** argv) try {
    auto arg = [&](int i, int fallback) { return argc > i ? std::atoi(argv[i]) : fallback; };
    const int part = arg(1,0), parts = arg(2,1), limit = arg(3,1000), frames = arg(4,12);
    auto display = eglGetDisplay(EGL_DEFAULT_DISPLAY);
    require(eglInitialize(display,nullptr,nullptr),"EGL");
    EGLint attributes[] = {EGL_SURFACE_TYPE,EGL_PBUFFER_BIT,EGL_RENDERABLE_TYPE,EGL_OPENGL_ES3_BIT,EGL_RED_SIZE,8,EGL_GREEN_SIZE,8,EGL_BLUE_SIZE,8,EGL_NONE};
    EGLConfig config; EGLint n;
    require(eglChooseConfig(display,attributes,&config,1,&n) && n,"EGL config");
    EGLint size[] = {EGL_WIDTH,426,EGL_HEIGHT,240,EGL_NONE}, version[] = {EGL_CONTEXT_CLIENT_VERSION,3,EGL_NONE};
    auto surface = eglCreatePbufferSurface(display,config,size);
    require(eglMakeCurrent(display,surface,surface,eglCreateContext(display,config,EGL_NO_CONTEXT,version)),"EGL context");
    std::vector<fs::path> files;
    for (auto& f : fs::directory_iterator("Sources/MilkDropKit/Resources/Presets")) if (f.path().extension() == ".milk") files.push_back(f.path());
    std::sort(files.begin(), files.end());
    std::vector<uint8_t> packet(384 * 1024);
    std::vector<float> pcm(4096);
    int tested = 0, bad = 0, skipped = 0, large = 0;
    std::vector<double> local, remote;
    for (size_t i = part; i < files.size() && tested < limit; i += parts) {
        const uint32_t seed = 11 + i;
        Side a(seed), b(seed);  // the same noise textures
        std::unique_ptr<void, decltype(&md_scene_destroy)> sender(md_scene_create(seed), md_scene_destroy);
        const uint8_t title[4 * 4 * 4]{255,255,255,255};
        a.scene.title(nullptr,0,0,0);
        auto show = [&](size_t k, uint64_t id, double blend) {
            std::ifstream f(files[k % files.size()],std::ios::binary);
            std::vector<uint8_t> text((std::istreambuf_iterator<char>(f)),{});
            require(a.show(files[k % files.size()],id,blend,false) && b.show(files[k % files.size()],id,blend,true),"Preset failed");
            require(md_scene_show(sender.get(),text.data(),int(text.size()),id,blend),"Sender failed");
        };
        try {
            show(i,1,0);
            bool same = true;
            for (int f = 0; f < frames && same; ++f) {
                if (f == frames / 3) {
                    show(i + 1,2,.12);
                    a.scene.title(title,4,4,.15);
                    b.scene.title(title,4,4,0);
                    md_scene_title(sender.get(),77,.15);
                }
                for (int k = 0; k < 2048; ++k) {
                    const double t = (f * 1600 + k) / 48000.;
                    pcm[2*k] = float(.4 * std::sin(t * 700));
                    pcm[2*k+1] = float(.3 * std::sin(t * 5000));
                }
                const double now = 1 + f / 30.;
                const int length = md_scene_render(sender.get(),pcm.data(),426,240,48000,now,60,4,packet.data(),int(packet.size()));
                auto start = seconds();
                const bool drawn = a.scene.render(pcm.data(),426,240,48000,now,milk::Pace{60});
                local.push_back(seconds() - start);
                if (length == 0) { ++large; break; }  // the projector computes these itself
                if (!drawn || length < 0) { require(!drawn && length < 0,"Only one side failed"); ++skipped; break; }
                auto first = a.pixels(426,240);
                start = seconds();
                require(b.scene.replay(packet.data(),length,426,240,77,now),"Replay failed");
                remote.push_back(seconds() - start);
                const auto second = b.pixels(426,240);
                same = first == second;
                if (!same) {
                    int count = 0, most = 0, x = 0, y = 0;
                    for (int k = 0; k < 426 * 240; ++k) {
                        int d = 0;
                        for (int c = 0; c < 4; ++c) d = std::max(d, std::abs(first[4*k+c] - second[4*k+c]));
                        if (d && !count++) { x = k % 426; y = k / 426; }
                        most = std::max(most, d);
                    }
                    std::cerr << files[i] << ": " << count << " different pixels in frame " << f << ", by up to " << most << ", first at " << x << ", " << y << '\n';
                }
            }
            bad += !same;
            require(glGetError() == GL_NO_ERROR,"GLES error");
            // A damaged packet must leave the picture as it was.
            auto last = b.pixels(426,240);
            packet[4] ^= 1;
            require(!b.scene.replay(packet.data(),400,426,240,77,9) && last == b.pixels(426,240),"Damaged packet drew");
        } catch (const std::exception& e) { std::cerr << files[i] << ": " << e.what() << '\n'; ++bad; }
        ++tested;
    }
    std::cout << tested << " presets, " << bad << " failed, " << skipped << " without a picture on either side, " << large << " too large, local "
              << median(local) << " ms, packets " << median(remote) << " ms" << std::endl;
    return bad != 0;
} catch (const std::exception& e) { std::cerr << e.what() << '\n'; return 2; }
