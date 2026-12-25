#include <GLES3/gl3.h>
#include <GLES2/gl2ext.h>
#include <jni.h>
#include <android/asset_manager_jni.h>
#include <android/imagedecoder.h>
#include <android/bitmap.h>
#include <android/log.h>
#include "EGLCompiler.hpp"

#include <algorithm>
#include <array>
#include <cmath>
#include <complex>
#include <cstring>
#include <utility>
#include <memory>
#include <string>


namespace {
using namespace milk;

void report(const char* reason) {
    __android_log_print(ANDROID_LOG_ERROR, "MusicSync.MilkDrop", "%s", reason);
}

gles::ImagePtr decode(const fs::path& path) {
    std::ifstream file(path, std::ios::binary | std::ios::ate);
    auto n = file.tellg();
    if (n < 1 || n > 8 * 1024 * 1024) return nullptr;
    std::vector<uint8_t> bytes(static_cast<size_t>(n));
    file.seekg(0);
    if (!file.read(reinterpret_cast<char*>(bytes.data()), n)) return nullptr;
    AImageDecoder* raw = nullptr;
    if (AImageDecoder_createFromBuffer(bytes.data(), bytes.size(), &raw) != ANDROID_IMAGE_DECODER_SUCCESS)
        return nullptr;
    std::unique_ptr<AImageDecoder, decltype(&AImageDecoder_delete)> decoder(raw, AImageDecoder_delete);
    const auto* header = AImageDecoder_getHeaderInfo(raw);
    int w = AImageDecoderHeaderInfo_getWidth(header), h = AImageDecoderHeaderInfo_getHeight(header);
    if (w <= 0 || h <= 0 || w > 16384 || h > 16384) return nullptr;
    const double ratio = std::min(1.0, 1024.0 / std::max(w, h));
    w = std::max(1, int(w * ratio));
    h = std::max(1, int(h * ratio));
    if (AImageDecoder_setTargetSize(raw, w, h) != ANDROID_IMAGE_DECODER_SUCCESS ||
        AImageDecoder_setAndroidBitmapFormat(raw, ANDROID_BITMAP_FORMAT_RGBA_8888) != ANDROID_IMAGE_DECODER_SUCCESS)
        return nullptr;
    std::vector<uint8_t> rgba(size_t(w) * h * 4);
    if (AImageDecoder_decodeImage(raw, rgba.data(), w * 4, rgba.size()) != ANDROID_IMAGE_DECODER_SUCCESS)
        return nullptr;
    auto image = std::make_shared<gles::Image>();
    image->initialize(w, h, rgba.data());
    return image;
}

/// GPU time of whole frames. Results arrive some frames later and nothing waits for them.
struct GpuTimer {
    static constexpr unsigned size = 8;
    PFNGLBEGINQUERYEXTPROC start = nullptr;
    PFNGLENDQUERYEXTPROC stop = nullptr;
    PFNGLGETQUERYOBJECTUI64VEXTPROC result = nullptr;
    GLuint queries[size]{};
    unsigned head = 0, tail = 0;
    bool open = false;
    int64_t total = 0;
    void initialize() {
        const auto* names = reinterpret_cast<const char*>(glGetString(GL_EXTENSIONS));
        if (!names || !strstr(names, "GL_EXT_disjoint_timer_query")) return;
        start = reinterpret_cast<PFNGLBEGINQUERYEXTPROC>(eglGetProcAddress("glBeginQueryEXT"));
        stop = reinterpret_cast<PFNGLENDQUERYEXTPROC>(eglGetProcAddress("glEndQueryEXT"));
        result = reinterpret_cast<PFNGLGETQUERYOBJECTUI64VEXTPROC>(eglGetProcAddress("glGetQueryObjectui64vEXT"));
        if (supported()) glGenQueries(size, queries);
        while (glGetError() != GL_NO_ERROR) {}
    }
    bool supported() const { return start && stop && result; }
    void begin() {
        if (!supported() || head - tail == size) return;
        start(GL_TIME_ELAPSED_EXT, queries[head % size]);
        open = true;
    }
    void end() {
        if (open) { stop(GL_TIME_ELAPSED_EXT); ++head; }
        open = false;
        for (; tail != head; ++tail) {
            GLuint ready = 0;
            glGetQueryObjectuiv(queries[tail % size], GL_QUERY_RESULT_AVAILABLE, &ready);
            if (!ready) break;
            GLuint64 time = 0;
            result(queries[tail % size], GL_QUERY_RESULT, &time);
            if (time < 1'000'000'000) total += int64_t(time);
        }
        // An error here would look like a failed frame.
        if (glGetError() != GL_NO_ERROR) start = nullptr;
    }
    int64_t take() { return supported() ? std::exchange(total, 0) : -1; }
    ~GpuTimer() { if (queries[0]) glDeleteQueries(size, queries); }
};
struct Timed {
    GpuTimer& timer;
    explicit Timed(GpuTimer& t) : timer(t) { timer.begin(); }
    ~Timed() { timer.end(); }
};

struct Engine {
    gles::GPU gpu;
    gles::Engine scene{gpu};
    gles::Compiler compiler;
    Textures assets;
    int width = 0, height = 0;
    float stereo[4096]{};
    std::vector<uint8_t> packet;
    GpuTimer timer;
    explicit Engine(const std::string& path) {
        assets.add(path);
        gpu.initialize();
        scene.initialize(0, 8192);
        timer.initialize();
    }
};

std::string pathString(JNIEnv* env, jstring value) {
    auto chars = env->GetStringUTFChars(value, nullptr);
    if (!chars) throw std::runtime_error("Missing asset path");
    std::string path(chars);
    env->ReleaseStringUTFChars(value, chars);
    return path;
}
using Complex = std::complex<float>;
constexpr int N = 2048;

struct FFT {
    std::array<Complex, N / 2> twiddle;
    std::array<float, N> window;
    FFT() {
        for (int i = 0; i < N; ++i) {
            float angle = -2.f * M_PI * i / N;
            if (i < N / 2) twiddle[i] = std::polar(1.f, angle);
            window[i] = (.5f - .5f * cosf(angle)) / 65536.f;
        }
    }
    void bands(const short* pcm, float* levels, int count) const {
        std::array<Complex, N> data;
        for (int i = 0, j = 0; i < N; ++i) {
            data[j] = (pcm[i * 2] + pcm[i * 2 + 1]) * window[i];
            int b = N / 2;
            while (b && (j & b)) {
                j ^= b;
                b >>= 1;
            }
            j |= b;
        }
        for (int len = 2; len <= N; len *= 2)
            for (int i = 0; i < N; i += len)
                for (int j = 0; j < len / 2; ++j) {
                    auto t = data[i + j + len / 2] * twiddle[j * N / len];
                    data[i + j + len / 2] = data[i + j] - t;
                    data[i + j] += t;
                }
        auto bin = [count](int i) { return int(lround(40. * pow(400., double(i) / count) * N / 48000)); };
        for (int i = 0; i < count; ++i) {
            float peak = 0;
            int first = bin(i), end = std::max(first + 1, bin(i + 1));
            for (int j = first; j < end; ++j) peak = std::max(peak, std::norm(data[j]));
            levels[i] = std::clamp(1.f + log10f(std::max(1e-18f, peak * 16 / (N * N))) / 7.f, 0.f, 1.f);
        }
    }
};
}  // namespace
#define JNI(name) extern "C" JNIEXPORT name JNICALL
#define METHOD(n) Java_dev_cofob_projector_Display_##n
JNI(void) METHOD(spectrum)(JNIEnv* e, jclass, jshortArray pcm, jfloatArray bands) {
    static const FFT fft;
    auto* input = e->GetShortArrayElements(pcm, nullptr);
    auto* out = e->GetFloatArrayElements(bands, nullptr);
    fft.bands(input, out, e->GetArrayLength(bands));
    e->ReleaseFloatArrayElements(bands, out, 0);
    e->ReleaseShortArrayElements(pcm, input, JNI_ABORT);
}
/// The shaders of known presets as the original's compiler made them. Without them the text of a preset is translated.
JNI(void) METHOD(originalShaders)(JNIEnv* e, jclass, jobject manager) {
    static const bool ready = [&] {
        // Both stay open for the life of the process, because the bytes are a map of the package.
        auto* assets = AAssetManager_fromJava(e, e->NewGlobalRef(manager));
        auto* file = assets ? AAssetManager_open(assets, "OriginalShaders.bin", AASSET_MODE_BUFFER) : nullptr;
        const auto* bytes = file ? static_cast<const uint8_t*>(AAsset_getBuffer(file)) : nullptr;
        return bytes && md_original_shaders(bytes, intptr_t(AAsset_getLength64(file)));
    }();
    if (!ready) report("OriginalShaders.bin is missing or damaged");
}
/// `profile`: `RenderProfile` of MilkDropKit. 0 has a mesh with fewer cells. 1 has that of the original and the order of its
/// operations. With 2 the shaders also calculate its picture on any GPU, which is slow. `programs`: the folder of the linked
/// programs, which the system may empty. `compat`: see `md_set_compat`. One engine exists at a time.
JNI(jlong) METHOD(create)(JNIEnv* e, jclass, jstring path, jstring programs, jint profile, jint compat) {
    md_set_compat(compat);
    gles::fixed::use(profile == 2);
    gles::fixed::keepsOrder() = profile > 0;
    try {
        gles::programs::use(pathString(e, programs));
        return reinterpret_cast<jlong>(new Engine(pathString(e, path)));
    }
    catch (const std::exception& ex) { report(ex.what()); return 0; }
}
JNI(void) METHOD(destroy)(JNIEnv*, jclass, jlong ptr) {
    delete reinterpret_cast<Engine*>(ptr);
}
JNI(void) METHOD(resize)(JNIEnv*, jclass, jlong ptr, jint w, jint h) {
    auto* engine = reinterpret_cast<Engine*>(ptr);
    engine->width = w;
    engine->height = h;
}
JNI(jint) METHOD(load)(JNIEnv* e, jclass, jlong ptr, jstring path, jdouble blend, jboolean custom, jboolean preload, jboolean remote) {
    try {
        auto* engine = reinterpret_cast<Engine*>(ptr);
        auto file = pathString(e, path);
        auto folders = engine->assets;
        if (custom) folders.add(file + ".textures");
        auto status = engine->compiler.poll(engine->scene,file,blend,folders,decode,preload,remote);
        if (status && !engine->compiler.log.empty()) report(engine->compiler.log.c_str());
        return status;
    } catch (const std::exception& ex) { report(ex.what()); return -1; }
}
JNI(void) METHOD(title)(JNIEnv* e, jclass, jlong ptr, jint w, jint h, jbyteArray bitmap, jdouble seconds) {
    auto* engine = reinterpret_cast<Engine*>(ptr);
    if (!engine) return;
    try {
        if (!bitmap) { engine->scene.title(nullptr,0,0,0); return; }
        if (w < 1 || h < 1 || w > 2048 || h > 2048 || e->GetArrayLength(bitmap) < w*h*4) return;
        std::vector<uint8_t> pixels(size_t(w)*h*4);
        e->GetByteArrayRegion(bitmap,0,w*h*4,reinterpret_cast<jbyte*>(pixels.data()));
        for (size_t i=0; i<pixels.size(); i+=4)
            if (pixels[i+3]) pixels[i] = pixels[i+1] = pixels[i+2] = 255;
        engine->scene.title(pixels.data(),w,h,seconds);
    } catch (const std::exception& ex) { report(ex.what()); }
}
JNI(jboolean) METHOD(draw)(JNIEnv* e, jclass, jlong ptr, jshortArray pcm, jboolean limit,
                          jint style, jboolean peaks, jboolean segments, jfloat falloff, jfloat scale, jint palette, jboolean fast,
                          jint effect, jint steps) {
    auto* engine = reinterpret_cast<Engine*>(ptr);
    if (!engine || !pcm || e->GetArrayLength(pcm) < 4096) return false;
    jshort samples[4096];
    e->GetShortArrayRegion(pcm, 0, 4096, samples);
    for (int i = 0; i < 4096; ++i) engine->stereo[i] = samples[i] / 32768.f;
    try {
        Timed timed(engine->timer);
        if (style != 2) {
            MDClassic config{style,peaks,segments,limit,palette,falloff,scale};
            return engine->scene.classic(engine->stereo,engine->width,engine->height,48000,seconds(),config)
                && glGetError() == GL_NO_ERROR;
        }
        engine->gpu.fastFeedback = fast;
        engine->gpu.limitBrightness(limit);
        if (!engine->scene.render(engine->stereo, engine->width, engine->height, 48000, seconds(), {double(effect), steps})) return false;
        return glGetError() == GL_NO_ERROR;
    } catch (const std::exception& ex) { report(ex.what()); return false; }
}
JNI(jboolean) METHOD(replay)(JNIEnv* e, jclass, jlong ptr, jbyteArray frame, jint caption, jboolean limit, jboolean fast) {
    auto* engine = reinterpret_cast<Engine*>(ptr);
    const auto length = frame ? e->GetArrayLength(frame) : 0;
    if (!engine || length < 1 || length > 384 * 1024) return false;
    engine->packet.resize(size_t(length));
    e->GetByteArrayRegion(frame, 0, length, reinterpret_cast<jbyte*>(engine->packet.data()));
    try {
        Timed timed(engine->timer);
        engine->gpu.fastFeedback = fast;
        engine->gpu.limitBrightness(limit);
        return engine->scene.replay(engine->packet.data(), length, engine->width, engine->height, uint32_t(caption), seconds())
            && glGetError() == GL_NO_ERROR;
    } catch (const std::exception& ex) { report(ex.what()); return false; }
}
JNI(jlong) METHOD(gpuTime)(JNIEnv*, jclass, jlong ptr) {
    return ptr ? reinterpret_cast<Engine*>(ptr)->timer.take() : -1;
}
JNI(jint) METHOD(sceneVersion)(JNIEnv*, jclass) { return md_scene_version(); }
